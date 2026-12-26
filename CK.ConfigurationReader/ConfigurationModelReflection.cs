using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CK.Core;

/// <summary>
/// Builds the descriptions of the models by reflection (the tools, the App builder, the engines and the tests). The
/// rules are the ones of <see cref="IConfigurationModel"/>; the engines generate the same descriptions as code
/// (CK.ConfigurationReader.Engine reads them from here).
/// </summary>
static class ConfigurationModelReflection
{
    static readonly object _lock = new object();
    static readonly Dictionary<Type, (ConfigurationModelDescription? D, string? Error)> _cache = new();
    static readonly Dictionary<Assembly, XDocument?> _docs = new();

    public static bool TryGet( Type modelType,
                               [NotNullWhen( true )] out ConfigurationModelDescription? description,
                               [NotNullWhen( false )] out string? error )
    {
        lock( _lock )
        {
            // A model being built (a model that contains itself, directly or not) is resolved lazily by its
            // properties: its description is in the cache when they are read.
            (description, error) = Build( modelType, new HashSet<Type>() );
            return description != null;
        }
    }

    static (ConfigurationModelDescription? D, string? Error) Build( Type t, HashSet<Type> building )
    {
        if( _cache.TryGetValue( t, out var cached ) ) return cached;
        var result = DoBuild( t, building );
        _cache[t] = result;
        return result;
    }

    static (ConfigurationModelDescription? D, string? Error) DoBuild( Type t, HashSet<Type> building )
    {
        if( !IsModel( t ) || t.IsGenericTypeDefinition )
        {
            if( !typeof( IConfigurationModel ).IsAssignableFrom( t ) && FindAttribute( t, "CK.Core.ConfigurationModelAttribute" ) != null )
            {
                return (null, $"The type '{t.FullName}' has a [ConfigurationModel] but doesn't implement IConfigurationModel: the interface makes a model.");
            }
            return (null, $"The type '{t.FullName}' is not a configuration model: it must be a concrete class that implements IConfigurationModel.");
        }
        var ctor = t.GetConstructor( BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, Type.EmptyTypes );
        if( ctor == null )
        {
            return (null, $"The configuration model '{t.FullName}' must have a parameterless constructor (public or not).");
        }
        building.Add( t );
        int modelMode = GetModelDefaultsMode( t );
        // The default values: a prototype (the required members are not checked by the run time).
        object prototype;
        try
        {
            prototype = ctor.Invoke( null );
        }
        catch( Exception ex )
        {
            return (null, $"Unable to create a default '{t.FullName}' configuration model: {(ex.InnerException ?? ex).Message}");
        }
        var nullability = new NullabilityInfoContext();
        var properties = new List<(ConfigurationPropertyDescription D, PropertyInfo P)>();
        var errors = new List<string>();
        // The keys are the declared and the inherited properties.
        foreach( var p in t.GetProperties( BindingFlags.Public | BindingFlags.Instance ) )
        {
            if( p.GetIndexParameters().Length > 0 || p.SetMethod == null || !p.SetMethod.IsPublic ) continue;
            if( properties.Any( x => x.P.Name == p.Name ) )
            {
                errors.Add( $"The configuration model '{t.FullName}' has two properties '{p.Name}' (a property hides an inherited one): a key is declared once." );
                continue;
            }
            // "Defaults" is reserved at any level: it holds the defaults of the sections below.
            if( p.Name.Equals( ConfigurationSectionExtension.DefaultsKey, StringComparison.OrdinalIgnoreCase ) )
            {
                errors.Add( $"The configuration model '{t.FullName}' has a property '{p.Name}': \"{ConfigurationSectionExtension.DefaultsKey}\" is a reserved key (it holds the defaults of the sections below)." );
                continue;
            }
            // "SealedSection" is reserved at any level: it seals its section.
            if( p.Name.Equals( ConfigurationModelReader.SealedSectionKey, StringComparison.OrdinalIgnoreCase ) )
            {
                errors.Add( $"The configuration model '{t.FullName}' has a property '{p.Name}': \"{ConfigurationModelReader.SealedSectionKey}\" is a reserved key (it seals its section)." );
                continue;
            }
            if( TryDescribe( t, p, modelMode, prototype, nullability, building, out var d, out var e ) ) properties.Add( (d, p) );
            else errors.Add( e );
        }
        var slots = properties.Where( x => x.D.Kind == ConfigurationPropertyKind.SectionKinds ).Select( x => x.P.Name ).ToList();
        if( slots.Count > 1 )
        {
            errors.Add( $"The configuration model '{t.FullName}' has {slots.Count} slots properties ('{string.Join( "', '", slots )}'): a model has at most one." );
        }
        var entries = properties.Where( x => x.D.Kind == ConfigurationPropertyKind.Entries ).Select( x => x.P.Name ).ToList();
        if( entries.Count > 1 )
        {
            errors.Add( $"The configuration model '{t.FullName}' has {entries.Count} entries properties ('{string.Join( "', '", entries )}'): a model has at most one." );
        }
        // The undescribed keys of a section are the slots or the entries of its model.
        if( entries.Count > 0 && slots.Count > 0 )
        {
            errors.Add( $"The configuration model '{t.FullName}' has entries ('{string.Join( "', '", entries )}') and slots ('{string.Join( "', '", slots )}'): a model has one or the other." );
        }
        if( errors.Count > 0 ) return (null, string.Join( Environment.NewLine, errors ));
        var props = properties.Select( x => x.P ).ToArray();
        var description = new ConfigurationModelDescription( t,
                                                             GetDocumentation( t.Assembly, "T:" + DocName( t ) ),
                                                             properties.Select( x => x.D ).ToImmutableArray(),
                                                             values =>
                                                             {
                                                                 var m = ctor.Invoke( null );
                                                                 for( int i = 0; i < props.Length; i++ )
                                                                 {
                                                                     if( values.Has( i ) ) props[i].SetValue( m, values[i] );
                                                                 }
                                                                 return m;
                                                             },
                                                             isNearestDefaults: modelMode == _nearest );
        return (description, null);
    }

    static bool TryDescribe( Type model,
                             PropertyInfo p,
                             int modelMode,
                             object prototype,
                             NullabilityInfoContext nullability,
                             HashSet<Type> building,
                             [NotNullWhen( true )] out ConfigurationPropertyDescription? description,
                             [NotNullWhen( false )] out string? error )
    {
        description = null;
        error = null;
        var type = p.PropertyType;
        bool isNullable = nullability.Create( p ).WriteState == NullabilityState.Nullable;
        if( Nullable.GetUnderlyingType( type ) is Type u )
        {
            type = u;
            isNullable = true;
        }
        int? ownMode = GetDefaultsMode( p );
        if( ownMode != null && modelMode == _nearest )
        {
            error = $"The property '{p.Name}' of the configuration model '{model.FullName}' has a [ConfigurationDefaults]: the section of a DefaultsMode.Nearest model is taken whole.";
            return false;
        }
        ConfigurationPropertyKind kind;
        Type? valueType = null;
        Type? modelType = null;
        Func<object, object>? createCollection = null;
        var slotsAttribute = p.GetCustomAttribute<ConfigurationSectionKindsAttribute>( inherit: false );
        if( slotsAttribute != null || type == typeof( ConfigurationSlots ) )
        {
            if( slotsAttribute == null || type != typeof( ConfigurationSlots ) )
            {
                error = $"The property '{p.Name}' of the configuration model '{model.FullName}' must be a ConfigurationSlots decorated with [ConfigurationSectionKinds( kinds )]: one goes without the other.";
                return false;
            }
            if( slotsAttribute.Kinds is not { Length: > 0 } kinds || kinds.Any( string.IsNullOrWhiteSpace ) )
            {
                error = $"The [ConfigurationSectionKinds] of '{model.FullName}.{p.Name}' must declare at least one kind (and no empty one).";
                return false;
            }
            if( ownMode != null )
            {
                error = $"The slots property '{p.Name}' of the configuration model '{model.FullName}' has a [ConfigurationDefaults]: each slot has its own \"Defaults\".";
                return false;
            }
            description = new ConfigurationPropertyDescription( p.Name,
                                                                ConfigurationPropertyKind.SectionKinds,
                                                                null,
                                                                null,
                                                                isRequired: false,
                                                                isNullable: false,
                                                                hasDefault: false,
                                                                ConfigurationLevel.Init,
                                                                isSecret: false,
                                                                isPerDeployment: false,
                                                                schemaUri: null,
                                                                GetDocumentation( p.DeclaringType!.Assembly, "P:" + DocName( p.DeclaringType ) + "." + p.Name ),
                                                                sectionKinds: kinds );
            return true;
        }
        bool isEntries = p.IsDefined( typeof( ConfigurationEntriesAttribute ), inherit: false );
        if( isEntries )
        {
            if( !TryGetDictionaryValue( type, out var entry ) || !IsModel( entry ) )
            {
                error = $"The property '{p.Name}' of the configuration model '{model.FullName}' decorated with [ConfigurationEntries] must be an IReadOnlyDictionary<string, TModel> of a configuration model.";
                return false;
            }
            kind = ConfigurationPropertyKind.Entries;
            modelType = entry;
            createCollection = DictionaryFactory( entry );
        }
        else if( IsOpaque( type ) )
        {
            kind = ConfigurationPropertyKind.Opaque;
        }
        else if( IsBasic( type ) )
        {
            kind = ConfigurationPropertyKind.Value;
            valueType = type;
        }
        else if( IsModel( type ) )
        {
            kind = ConfigurationPropertyKind.Model;
            modelType = type;
        }
        else if( TryGetListItem( type, out var item ) && (IsBasic( item ) || IsModel( item )) )
        {
            kind = ConfigurationPropertyKind.List;
            if( IsModel( item ) ) modelType = item;
            else valueType = item;
            createCollection = o =>
            {
                var source = (IReadOnlyList<object?>)o;
                var a = Array.CreateInstance( item, source.Count );
                for( int i = 0; i < source.Count; i++ ) a.SetValue( source[i], i );
                return a;
            };
        }
        else if( TryGetDictionaryValue( type, out var value ) && (IsModel( value ) || IsBasic( value )) )
        {
            kind = ConfigurationPropertyKind.Dictionary;
            if( IsModel( value ) ) modelType = value;
            else valueType = value;
            createCollection = DictionaryFactory( value );
        }
        else
        {
            error = $"The property '{p.Name}' of the configuration model '{model.FullName}' has an unsupported type '{p.PropertyType}': a basic value "
                    + "(string, bool, int, long, double, decimal, enum, TimeSpan, Guid, Uri, ConfigurationSecretValue), a configuration model, an array or a read only list "
                    + "of them, a IReadOnlyDictionary<string, model or basic value>, or an IConfiguration is expected.";
            return false;
        }
        // A nested model must be valid too (its errors are the errors of this one).
        Func<ConfigurationModelDescription>? nested = null;
        if( modelType != null )
        {
            if( !building.Contains( modelType ) )
            {
                var (_, nestedError) = Build( modelType, building );
                if( nestedError != null )
                {
                    error = nestedError;
                    return false;
                }
            }
            var m = modelType;
            nested = () => { lock( _lock ) return _cache[m].D!; };
        }
        var devDefault = GetDevDefault( p );
        if( devDefault != null && valueType != typeof( ConfigurationSecretValue ) )
        {
            error = $"The property '{p.Name}' of the configuration model '{model.FullName}' has a [ConfigurationDevDefault]: only a secret (a ConfigurationSecretValue) has a development default.";
            return false;
        }
        bool isTypeNames = HasAttribute( p, "CK.Core.ConfigurationTypeNamesAttribute" );
        if( isTypeNames && (kind != ConfigurationPropertyKind.List || valueType != typeof( string ) || modelType != null) )
        {
            error = $"The property '{p.Name}' of the configuration model '{model.FullName}' has a [ConfigurationTypeNames]: only a list of strings holds type names.";
            return false;
        }
        bool isRequired = // The C# required keyword, or the attribute (a model created by others than its reader).
                          p.IsDefined( typeof( RequiredMemberAttribute ), inherit: false )
                          || p.IsDefined( typeof( ConfigurationRequiredAttribute ), inherit: false );
        var level = p.GetCustomAttribute<ConfigurationLevelAttribute>()?.Level ?? ConfigurationLevel.Init;
        bool isBuildOutput = p.IsDefined( typeof( ConfigurationBuildOutputAttribute ), inherit: false );
        if( isBuildOutput && (level != ConfigurationLevel.Compile || isRequired) )
        {
            error = $"The property '{p.Name}' of the configuration model '{model.FullName}' has a [ConfigurationBuildOutput]: it must be [Compile] and not required (the build writes it, never the configuration).";
            return false;
        }
        var current = p.GetValue( prototype );
        bool hasDefault = current != null && !(p.PropertyType.IsValueType && current.Equals( Activator.CreateInstance( p.PropertyType ) ));
        description = new ConfigurationPropertyDescription( p.Name,
                                                            kind,
                                                            valueType,
                                                            nested,
                                                            isRequired,
                                                            isNullable,
                                                            hasDefault,
                                                            level,
                                                            // A ConfigurationSecretValue is a secret: its type says it.
                                                            valueType == typeof( ConfigurationSecretValue ),
                                                            p.IsDefined( typeof( ConfigurationPerDeploymentAttribute ), inherit: false ),
                                                            p.GetCustomAttribute<ConfigurationSchemaAttribute>()?.SchemaUri,
                                                            // An inherited property is documented by its declaring type.
                                                            GetDocumentation( p.DeclaringType!.Assembly, "P:" + DocName( p.DeclaringType ) + "." + p.Name ),
                                                            createCollection,
                                                            kind == ConfigurationPropertyKind.Value && hasDefault ? current : null,
                                                            isNoDefaults: (ownMode ?? modelMode) == _none,
                                                            devDefault: devDefault,
                                                            isTypeNames: isTypeNames,
                                                            isNearestDefaults: ownMode == _nearest,
                                                            isBuildOutput: isBuildOutput );
        return true;
    }

    // Creates a case insensitive Dictionary<string, value> from the read entries.
    static Func<object, object> DictionaryFactory( Type value )
    {
        var dictionaryType = typeof( Dictionary<,> ).MakeGenericType( typeof( string ), value );
        return o =>
        {
            var d = (IDictionary)Activator.CreateInstance( dictionaryType, StringComparer.OrdinalIgnoreCase )!;
            foreach( var e in (IReadOnlyList<KeyValuePair<string, object?>>)o ) d.Add( e.Key, e.Value );
            return d;
        };
    }

    internal static bool IsModel( Type t ) => ConfigurationOwner.IsModel( t );

    internal static bool IsBasic( Type t ) => t.IsEnum
                                              || t == typeof( string ) || t == typeof( bool ) || t == typeof( int ) || t == typeof( long )
                                              || t == typeof( double ) || t == typeof( decimal )
                                              || t == typeof( TimeSpan ) || t == typeof( Guid ) || t == typeof( Uri )
                                              || t == typeof( ConfigurationSecretValue );

    internal static bool IsOpaque( Type t ) => t.FullName is "Microsoft.Extensions.Configuration.IConfiguration"
                                                          or "Microsoft.Extensions.Configuration.IConfigurationSection"
                                                          or "CK.Core.ImmutableConfigurationSection";

    internal static bool TryGetListItem( Type t, [NotNullWhen( true )] out Type? item )
    {
        if( t.IsArray && t.GetArrayRank() == 1 )
        {
            item = t.GetElementType()!;
            return true;
        }
        if( t.IsGenericType )
        {
            var def = t.GetGenericTypeDefinition();
            if( def == typeof( IReadOnlyList<> ) || def == typeof( IReadOnlyCollection<> ) || def == typeof( IEnumerable<> ) )
            {
                item = t.GetGenericArguments()[0];
                return true;
            }
        }
        item = null;
        return false;
    }

    internal static bool TryGetDictionaryValue( Type t, [NotNullWhen( true )] out Type? value )
    {
        if( t.IsGenericType && t.GetGenericArguments() is [var k, var v] && k == typeof( string ) )
        {
            var def = t.GetGenericTypeDefinition();
            if( def == typeof( IReadOnlyDictionary<,> ) || def == typeof( IDictionary<,> ) || def == typeof( Dictionary<,> ) )
            {
                value = v;
                return true;
            }
        }
        value = null;
        return false;
    }

    // The documentation identifier of a type: its full name, a nested type with a dot.
    static string DocName( Type t ) => t.FullName!.Replace( '+', '.' );

    // The [ConfigurationDevDefault] is read by its name: the catalog of the configurator reads the models of an older
    // CK.Abstractions (the one of the profile) that doesn't have it.
    static string? GetDevDefault( PropertyInfo p )
    {
        foreach( var a in p.GetCustomAttributesData() )
        {
            if( a.AttributeType.FullName == "CK.Core.ConfigurationDevDefaultAttribute"
                && a.ConstructorArguments.Count == 1
                && a.ConstructorArguments[0].Value is string template )
            {
                return template;
            }
        }
        return null;
    }

    // The [ConfigurationTypeNames] is read by its name, as the [ConfigurationDevDefault]: an older CK.Abstractions doesn't
    // have it.
    static bool HasAttribute( PropertyInfo p, string fullName ) => p.GetCustomAttributesData().Any( a => a.AttributeType.FullName == fullName );

    // The values of DefaultsMode: the enum and its attributes are read by their names too, no code here can refer to them.
    const int _nearest = 1;
    const int _none = 2;

    // The mode of a model: its [ConfigurationModel], or the one of its nearest decorated base class.
    static int GetModelDefaultsMode( Type t )
    {
        for( Type? c = t; c != null; c = c.BaseType )
        {
            if( FindAttribute( c, "CK.Core.ConfigurationModelAttribute" ) is { } a )
            {
                foreach( var n in a.NamedArguments )
                {
                    if( n.MemberName == "Defaults" && n.TypedValue.Value is int mode ) return mode;
                }
                return 0;
            }
        }
        return 0;
    }

    // The mode of a property that has one.
    static int? GetDefaultsMode( PropertyInfo p )
    {
        return FindAttribute( p, "CK.Core.ConfigurationDefaultsAttribute" ) is { ConstructorArguments: [{ Value: int mode }] } ? mode : null;
    }

    static CustomAttributeData? FindAttribute( MemberInfo m, string fullName ) => m.GetCustomAttributesData().FirstOrDefault( a => a.AttributeType.FullName == fullName );

    // The <summary> of a member in the Xml documentation file next to the assembly, as text: a code reference is its leaf
    // name, <c> and <code> become ` markers, the other tags are removed, the white spaces are collapsed. The paragraphs
    // and the lists are kept: they are separated by an empty line, an item of a list is a line that starts with "- " (or
    // "1. " when the list is numbered).
    static string? GetDocumentation( Assembly a, string memberId )
    {
        if( !_docs.TryGetValue( a, out var doc ) )
        {
            doc = null;
            try
            {
                if( !string.IsNullOrEmpty( a.Location ) )
                {
                    var path = Path.ChangeExtension( a.Location, ".xml" );
                    if( File.Exists( path ) ) doc = XDocument.Load( path );
                }
            }
            catch( Exception )
            {
                // No documentation: it is optional.
            }
            _docs[a] = doc;
        }
        var summary = doc?.Root?.Element( "members" )?.Elements( "member" )
                          .FirstOrDefault( m => (string?)m.Attribute( "name" ) == memberId )?.Element( "summary" );
        if( summary == null ) return null;
        var text = string.Join( "\n\n", GetBlocks( summary ).Select( b => b.Text ) );
        return text.Length == 0 ? null : text;
    }

    // The blocks of an element, in order: its paragraphs (one line each) and its lists (one line per item).
    static List<(string Text, bool IsList)> GetBlocks( XElement e )
    {
        var blocks = new List<(string Text, bool IsList)>();
        var current = new StringBuilder();
        AppendBlocks( blocks, current, e );
        EndParagraph( blocks, current );
        return blocks;
    }

    static void EndParagraph( List<(string Text, bool IsList)> blocks, StringBuilder current )
    {
        var text = Regex.Replace( current.ToString(), @"\s+", " " ).Trim();
        current.Clear();
        if( text.Length > 0 ) blocks.Add( (text, false) );
    }

    static void AppendBlocks( List<(string Text, bool IsList)> blocks, StringBuilder b, XElement e )
    {
        foreach( var n in e.Nodes() )
        {
            if( n is XText t ) b.Append( t.Value );
            else if( n is XElement c )
            {
                switch( c.Name.LocalName )
                {
                    case "para":
                        EndParagraph( blocks, b );
                        AppendBlocks( blocks, b, c );
                        EndParagraph( blocks, b );
                        break;
                    case "list":
                        EndParagraph( blocks, b );
                        var list = GetList( c );
                        if( list.Length > 0 ) blocks.Add( (list, true) );
                        break;
                    case "br":
                        b.Append( ' ' );
                        break;
                    case "see":
                    case "seealso":
                        if( !c.IsEmpty ) AppendBlocks( blocks, b, c );
                        else
                        {
                            var r = (string?)c.Attribute( "cref" ) ?? (string?)c.Attribute( "langword" ) ?? (string?)c.Attribute( "href" ) ?? "";
                            // "T:CK.Core.X" or "M:CK.Core.X.Y(System.Int32)": the leaf name.
                            int paren = r.IndexOf( '(' );
                            if( paren >= 0 ) r = r[..paren];
                            int colon = r.IndexOf( ':' );
                            if( colon >= 0 ) r = r[(colon + 1)..];
                            int dot = r.LastIndexOf( '.' );
                            b.Append( dot >= 0 ? r[(dot + 1)..] : r );
                        }
                        break;
                    case "paramref":
                    case "typeparamref":
                        b.Append( (string?)c.Attribute( "name" ) );
                        break;
                    case "c":
                    case "code":
                        b.Append( '`' );
                        AppendBlocks( blocks, b, c );
                        b.Append( '`' );
                        break;
                    default:
                        AppendBlocks( blocks, b, c );
                        break;
                }
            }
        }
    }

    // One line per item: "- text", "- term: description", or "1. text" when the list is numbered. The paragraphs of an item
    // are on its line, a list in an item is below it, indented. The header of a table is ignored.
    static string GetList( XElement list )
    {
        bool numbered = (string?)list.Attribute( "type" ) == "number";
        var lines = new List<string>();
        int number = 0;
        foreach( var item in list.Elements( "item" ) )
        {
            var term = item.Element( "term" );
            var description = item.Element( "description" );
            var blocks = GetBlocks( description ?? term ?? item );
            var text = string.Join( " ", blocks.Where( b => !b.IsList ).Select( b => b.Text ) );
            if( term != null && description != null )
            {
                var name = string.Join( " ", GetBlocks( term ).Select( b => b.Text ) );
                if( name.Length > 0 ) text = text.Length > 0 ? $"{name}: {text}" : name;
            }
            if( blocks.Count == 0 && text.Length == 0 ) continue;
            lines.Add( $"{(numbered ? $"{++number}." : "-")} {text}" );
            foreach( var nested in blocks.Where( b => b.IsList ) )
            {
                lines.AddRange( nested.Text.Split( '\n' ).Select( l => "  " + l ) );
            }
        }
        return string.Join( "\n", lines );
    }
}
