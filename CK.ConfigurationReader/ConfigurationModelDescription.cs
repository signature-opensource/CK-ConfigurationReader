using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace CK.Core;

/// <summary>
/// The kind of a property of a configuration model.
/// </summary>
public enum ConfigurationPropertyKind
{
    /// <summary>
    /// A basic value: a string, a boolean, a number, an enum (by name), a <c>TimeSpan</c>, a <c>Guid</c>, an <c>Uri</c>.
    /// </summary>
    Value,

    /// <summary>
    /// A nested model (<see cref="ConfigurationPropertyDescription.Model"/>).
    /// </summary>
    Model,

    /// <summary>
    /// A list of values (<see cref="ConfigurationPropertyDescription.ValueType"/>) or of models
    /// (<see cref="ConfigurationPropertyDescription.Model"/>).
    /// </summary>
    List,

    /// <summary>
    /// A dictionary by name of models (<see cref="ConfigurationPropertyDescription.Model"/>) or of values
    /// (<see cref="ConfigurationPropertyDescription.ValueType"/>).
    /// </summary>
    Dictionary,

    /// <summary>
    /// An opaque section (an <c>IConfiguration</c>), read by its consumer and described by its
    /// <see cref="ConfigurationPropertyDescription.SchemaUri"/>.
    /// </summary>
    Opaque,

    /// <summary>
    /// The slots of the model (<see cref="ConfigurationSectionKindsAttribute"/>, a <see cref="ConfigurationSlots"/>): the keys of the
    /// model's own section that it doesn't describe, the sections of the configurable types whose parent section kind is one
    /// of the <see cref="ConfigurationPropertyDescription.SectionKinds"/>. It is not a key.
    /// </summary>
    SectionKinds,

    /// <summary>
    /// The entries of the model (<see cref="ConfigurationEntriesAttribute"/>, an <c>IReadOnlyDictionary&lt;string, TModel&gt;</c>):
    /// the keys of the model's own section that it doesn't describe, each one read as a
    /// <see cref="ConfigurationPropertyDescription.Model"/>. It is not a key.
    /// </summary>
    Entries
}

/// <summary>
/// The description of a configuration model (see <see cref="IConfigurationModel"/>).
/// <para>
/// The tools, the App builder and the engines get it by reflection: <see cref="TryGet"/>. At run time, the code that an
/// engine generates builds it (with this constructor) and creates the model without reflection (an
/// <c>UnsafeAccessor</c> calls its constructor and its <c>init</c> setters): see CK.ConfigurationReader.Engine.
/// </para>
/// </summary>
public sealed class ConfigurationModelDescription
{
    readonly Func<ConfigurationModelValues, object> _create;

    /// <summary>
    /// Initializes a new description. Called by the generated code (and by the reflection of <see cref="TryGet"/>).
    /// </summary>
    /// <param name="modelType">The model type.</param>
    /// <param name="documentation">The summary of the model's Xml documentation, if any: its paragraphs and its lists are
    /// separated by an empty line, an item of a list is a line that starts with "- " or "1. ".</param>
    /// <param name="properties">The properties (the keys).</param>
    /// <param name="create">Creates a model from its read values.</param>
    /// <param name="isNearestDefaults">Whether the nearest level that has the section gives all of it (see <see cref="IsNearestDefaults"/>).</param>
    public ConfigurationModelDescription( Type modelType,
                                          string? documentation,
                                          ImmutableArray<ConfigurationPropertyDescription> properties,
                                          Func<ConfigurationModelValues, object> create,
                                          bool isNearestDefaults = false )
    {
        Throw.CheckNotNullArgument( modelType );
        Throw.CheckNotNullArgument( create );
        ModelType = modelType;
        Documentation = documentation;
        Properties = properties;
        IsNearestDefaults = isNearestDefaults;
        _create = create;
    }

    /// <summary>
    /// Gets the model type.
    /// </summary>
    public Type ModelType { get; }

    /// <summary>
    /// Gets the summary of the model's Xml documentation, if any: its paragraphs and its lists are
    /// separated by an empty line, an item of a list is a line that starts with "- " or "1. ".
    /// </summary>
    public string? Documentation { get; }

    /// <summary>
    /// Gets whether the nearest level that has the section of the model gives all of it: the farther levels don't complete
    /// it (the <c>Nearest</c> mode of its <c>[ConfigurationModel]</c>). The other modes are the ones of the properties
    /// (<see cref="ConfigurationPropertyDescription.IsNoDefaults"/>).
    /// </summary>
    public bool IsNearestDefaults { get; }

    /// <summary>
    /// Gets the properties, in their declaration order: their names are the keys of the section.
    /// </summary>
    public ImmutableArray<ConfigurationPropertyDescription> Properties { get; }

    /// <summary>
    /// Gets the slots property (<see cref="ConfigurationPropertyKind.SectionKinds"/>), if the model has one.
    /// </summary>
    public ConfigurationPropertyDescription? Slots
    {
        get
        {
            foreach( var p in Properties )
            {
                if( p.Kind == ConfigurationPropertyKind.SectionKinds ) return p;
            }
            return null;
        }
    }

    /// <summary>
    /// Gets the entries property (<see cref="ConfigurationPropertyKind.Entries"/>), if the model has one.
    /// </summary>
    public ConfigurationPropertyDescription? Entries
    {
        get
        {
            foreach( var p in Properties )
            {
                if( p.Kind == ConfigurationPropertyKind.Entries ) return p;
            }
            return null;
        }
    }

    /// <summary>
    /// Gets whether the section of the model can have a <see cref="ConfigurationSectionExtension.DefaultsKey"/> key: the
    /// model reads sections below its own (a nested model, a list or a dictionary of models, entries, slots), and a "Defaults"
    /// holds the defaults of the sections below it. The reader skips it as a reserved key. The section of a dictionary of
    /// models can also have one (the defaults of its entries): it is not an entry.
    /// </summary>
    public bool CanHaveDefaults
    {
        get
        {
            foreach( var p in Properties )
            {
                if( p.Model != null || p.Kind == ConfigurationPropertyKind.SectionKinds ) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Finds a property by its key (case insensitive, as the configuration keys). The slots and the entries properties
    /// are no keys.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns>The property or null.</returns>
    public ConfigurationPropertyDescription? Find( string key )
    {
        foreach( var p in Properties )
        {
            if( p.Kind != ConfigurationPropertyKind.SectionKinds
                && p.Kind != ConfigurationPropertyKind.Entries
                && string.Equals( p.Name, key, StringComparison.OrdinalIgnoreCase ) ) return p;
        }
        return null;
    }

    /// <summary>
    /// Gets the paths of the secrets (<see cref="ConfigurationPropertyDescription.IsSecret"/>) of the model, its nested
    /// models included, relative to its section (':' separated): an item of a list is <c>[*]</c>, an entry of a
    /// dictionary is <c>*</c> (the patterns of the configuration paths): <c>"Schemes:*:ClientSecret"</c>.
    /// </summary>
    /// <returns>The patterns of the secrets.</returns>
    public IEnumerable<string> GetSecretPaths() => GetSecrets().Select( s => s.Path );

    /// <summary>
    /// Gets the secrets (<see cref="ConfigurationPropertyDescription.IsSecret"/>) of the model, its nested models included:
    /// their paths as <see cref="GetSecretPaths"/>, whether they may be missing (a nullable property: the builder writes an
    /// optional handle) and the template of their development default (<see cref="ConfigurationDevDefaultAttribute"/>).
    /// </summary>
    /// <returns>The secrets.</returns>
    public IReadOnlyList<ConfigurationSecretPath> GetSecrets()
    {
        var secrets = new List<ConfigurationSecretPath>();
        CollectSecrets( this, null, secrets, 0 );
        return secrets;

        static void CollectSecrets( ConfigurationModelDescription d, string? path, List<ConfigurationSecretPath> secrets, int depth )
        {
            // A model that contains itself is a tree of unknown depth: its first levels only.
            if( depth > 8 ) return;
            foreach( var p in d.Properties )
            {
                var key = p.Kind == ConfigurationPropertyKind.Entries ? "*" : p.Name;
                var propertyPath = path == null ? key : $"{path}:{key}";
                if( p.IsSecret )
                {
                    // A secret is each item: an item of a list or a dictionary is required.
                    var itemPath = ItemPath( p, propertyPath );
                    secrets.Add( new ConfigurationSecretPath( itemPath, p.Kind == ConfigurationPropertyKind.Value && p.IsNullable, p.DevDefault ) );
                    continue;
                }
                if( p.Model != null ) CollectSecrets( p.Model, ItemPath( p, propertyPath ), secrets, depth + 1 );
            }
        }
    }

    /// <summary>
    /// Gets the paths of the values per deployment (<see cref="ConfigurationPropertyDescription.IsPerDeployment"/>) of
    /// the model, its nested models included, relative to its section (':' separated, with the patterns <c>[*]</c> and
    /// <c>*</c> as <see cref="GetSecretPaths"/>).
    /// </summary>
    /// <returns>The patterns of the values per deployment.</returns>
    public IEnumerable<string> GetPerDeploymentPaths()
    {
        var paths = new List<string>();
        Collect( this, null, paths, 0 );
        return paths;

        static void Collect( ConfigurationModelDescription d, string? path, List<string> paths, int depth )
        {
            // A model that contains itself is a tree of unknown depth: its first levels only.
            if( depth > 8 ) return;
            foreach( var p in d.Properties )
            {
                // An entry is a key of the section itself: the entries property is no key.
                var key = p.Kind == ConfigurationPropertyKind.Entries ? "*" : p.Name;
                var propertyPath = path == null ? key : $"{path}:{key}";
                // A value per deployment is the whole property.
                if( p.IsPerDeployment ) paths.Add( propertyPath );
                if( p.Model != null ) Collect( p.Model, ItemPath( p, propertyPath ), paths, depth + 1 );
            }
        }
    }

    static string ItemPath( ConfigurationPropertyDescription p, string propertyPath ) => p.Kind switch
    {
        ConfigurationPropertyKind.List => $"{propertyPath}:[*]",
        ConfigurationPropertyKind.Dictionary => $"{propertyPath}:*",
        _ => propertyPath
    };

    internal object Create( ConfigurationModelValues values ) => _create( values );

    /// <summary>
    /// Gets the description of a model type, built by reflection (once per type), or the error that says why the type
    /// is not a configuration model (it is not a concrete class that implements <see cref="IConfigurationModel"/>, a property type is not supported, it has
    /// no parameterless constructor).
    /// <para>
    /// For the tools, the App builder, the engines and the tests: the models that an App reads at run time are described
    /// by the code generated by its engines (no reflection, see CK.ConfigurationReader.Engine). The documentation comes
    /// from the Xml documentation file next to the model's assembly, when there is one.
    /// </para>
    /// </summary>
    /// <param name="modelType">The model type.</param>
    /// <param name="description">The description on success.</param>
    /// <param name="error">The reason why there is no description (for the logs) on failure.</param>
    /// <returns>True on success, false otherwise.</returns>
    public static bool TryGet( Type modelType,
                               [NotNullWhen( true )] out ConfigurationModelDescription? description,
                               [NotNullWhen( false )] out string? error )
    {
        Throw.CheckNotNullArgument( modelType );
        return ConfigurationModelReflection.TryGet( modelType, out description, out error );
    }

    /// <summary>
    /// Gets the description of a model type (see <see cref="TryGet"/>). Throws when the type is not a configuration model.
    /// </summary>
    /// <param name="modelType">The model type.</param>
    /// <returns>The description.</returns>
    public static ConfigurationModelDescription Get( Type modelType )
    {
        if( !TryGet( modelType, out var description, out var error ) ) Throw.ArgumentException( nameof( modelType ), error );
        return description;
    }

    /// <inheritdoc />
    public override string ToString() => ModelType.Name;
}

/// <summary>
/// A property of a configuration model: a key of its section.
/// </summary>
public sealed class ConfigurationPropertyDescription
{
    /// <summary>
    /// Initializes a new property description. Called by the generated code.
    /// </summary>
    /// <param name="name">The property name: the key.</param>
    /// <param name="kind">The kind of property.</param>
    /// <param name="valueType">The type of a value (the underlying type of a nullable), or of the items of a list of values.</param>
    /// <param name="model">The nested model, the model of the items of a list or of the entries of a dictionary.</param>
    /// <param name="isRequired">Whether the property is required.</param>
    /// <param name="isNullable">Whether the property is nullable.</param>
    /// <param name="hasDefault">Whether the property has an initializer.</param>
    /// <param name="level">The level of the value.</param>
    /// <param name="isSecret">Whether the value is a secret.</param>
    /// <param name="isPerDeployment">Whether each deployment writes the value.</param>
    /// <param name="schemaUri">The JSON Schema of an opaque property, if any.</param>
    /// <param name="documentation">The summary of the property's Xml documentation, if any: its paragraphs and its lists are
    /// separated by an empty line, an item of a list is a line that starts with "- " or "1. ".</param>
    /// <param name="createCollection">For a list or a dictionary: creates the property value from the read items (a list of values or models, or a list of named entries).</param>
    /// <param name="defaultValue">The default value of the property (its initializer), when it is a basic value: for the JSON Schema.</param>
    /// <param name="isNoDefaults">Whether the property is read on the owner's own section only (see <see cref="IsNoDefaults"/>).</param>
    /// <param name="sectionKinds">The kinds of a <see cref="ConfigurationPropertyKind.SectionKinds"/> property (<see cref="ConfigurationSectionKindsAttribute.Kinds"/>).</param>
    /// <param name="devDefault">The template of the development default of a secret (<see cref="ConfigurationDevDefaultAttribute"/>): for the tools.</param>
    /// <param name="isTypeNames">Whether the property is a list of type names (<see cref="ConfigurationTypeNamesAttribute"/>): a list of strings only.</param>
    /// <param name="isNearestDefaults">Whether the nearest level that has the property gives all of it (see <see cref="IsNearestDefaults"/>).</param>
    /// <param name="isBuildOutput">Whether the build writes the value (see <see cref="IsBuildOutput"/>).</param>
    public ConfigurationPropertyDescription( string name,
                                             ConfigurationPropertyKind kind,
                                             Type? valueType,
                                             Func<ConfigurationModelDescription>? model,
                                             bool isRequired,
                                             bool isNullable,
                                             bool hasDefault,
                                             ConfigurationLevel level,
                                             bool isSecret,
                                             bool isPerDeployment,
                                             string? schemaUri,
                                             string? documentation,
                                             Func<object, object>? createCollection = null,
                                             object? defaultValue = null,
                                             bool isNoDefaults = false,
                                             IReadOnlyList<string>? sectionKinds = null,
                                             string? devDefault = null,
                                             bool isTypeNames = false,
                                             bool isNearestDefaults = false,
                                             bool isBuildOutput = false )
    {
        Throw.CheckArgument( "The build writes Compile values only, and never a required one.", !isBuildOutput || (level == ConfigurationLevel.Compile && !isRequired) );
        IsBuildOutput = isBuildOutput;
        Throw.CheckArgument( "One mode only: read on the own section or from the nearest level.", !isNoDefaults || !isNearestDefaults );
        Throw.CheckArgument( "Only a secret has a development default.", devDefault == null || isSecret );
        Throw.CheckArgument( "Only a list of strings holds type names.",
                             !isTypeNames || (kind == ConfigurationPropertyKind.List && valueType == typeof( string ) && model == null) );
        IsTypeNames = isTypeNames;
        DevDefault = devDefault;
        IsNoDefaults = isNoDefaults;
        IsNearestDefaults = isNearestDefaults;
        if( kind == ConfigurationPropertyKind.SectionKinds )
        {
            Throw.CheckArgument( "A Slots property has at least one kind.", sectionKinds is { Count: > 0 } );
            SectionKinds = sectionKinds.ToImmutableArray();
        }
        else
        {
            Throw.CheckArgument( "Only a Slots property has kinds.", sectionKinds == null || sectionKinds.Count == 0 );
            SectionKinds = ImmutableArray<string>.Empty;
        }
        Throw.CheckNotNullOrWhiteSpaceArgument( name );
        Name = name;
        Kind = kind;
        ValueType = valueType;
        _model = model;
        IsRequired = isRequired;
        IsNullable = isNullable;
        HasDefault = hasDefault;
        Level = level;
        IsSecret = isSecret;
        IsPerDeployment = isPerDeployment;
        SchemaUri = schemaUri;
        Documentation = documentation;
        CreateCollection = createCollection;
        DefaultValue = defaultValue;
    }

    readonly Func<ConfigurationModelDescription>? _model;

    /// <summary>
    /// Gets the property name: the key of the section.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the kind of property.
    /// </summary>
    public ConfigurationPropertyKind Kind { get; }

    /// <summary>
    /// Gets the type of a <see cref="ConfigurationPropertyKind.Value"/> (the underlying type of a nullable value), or of the
    /// items of a list of values. Null otherwise.
    /// </summary>
    public Type? ValueType { get; }

    /// <summary>
    /// Gets the nested model, the model of the items of a list of models or of the entries of a dictionary. Null otherwise.
    /// </summary>
    public ConfigurationModelDescription? Model => _model?.Invoke();

    /// <summary>
    /// Gets whether the property is required (a <c>required</c> member).
    /// </summary>
    public bool IsRequired { get; }

    /// <summary>
    /// Gets whether the property is nullable (an optional key).
    /// </summary>
    public bool IsNullable { get; }

    /// <summary>
    /// Gets whether the property has a default value (an initializer: a value that is not the <c>default</c> of its type).
    /// </summary>
    public bool HasDefault { get; }

    /// <summary>
    /// Gets the level of the value (<see cref="ConfigurationLevelAttribute"/>, <see cref="ConfigurationLevel.Init"/> by default).
    /// </summary>
    public ConfigurationLevel Level { get; }

    /// <summary>
    /// Gets whether the value is a secret: the type of the property (or of its items) is
    /// <see cref="ConfigurationSecretValue"/>. The type says it: there is no attribute.
    /// </summary>
    public bool IsSecret { get; }

    /// <summary>
    /// Gets whether each deployment writes the value (<see cref="ConfigurationPerDeploymentAttribute"/> on the property).
    /// </summary>
    public bool IsPerDeployment { get; }

    /// <summary>
    /// Gets the template of the development default of a secret (<see cref="ConfigurationDevDefaultAttribute"/> on the
    /// property), for the tools (the builder writes it for a handle that has none): not at run time.
    /// </summary>
    public string? DevDefault { get; }

    /// <summary>
    /// Gets whether the property is read on the owner's own section only, never from the levels above it
    /// (the <c>None</c> mode of its <c>[ConfigurationDefaults]</c>, or of the <c>[ConfigurationModel]</c> of its model): a value
    /// in a level above is an error.
    /// </summary>
    public bool IsNoDefaults { get; }

    /// <summary>
    /// Gets whether the nearest level that has the property gives all of it (the <c>Nearest</c> mode of its
    /// <c>[ConfigurationDefaults]</c>): a nested model or a dictionary is not completed by the farther levels. The model of
    /// the property may say it too (<see cref="ConfigurationModelDescription.IsNearestDefaults"/>).
    /// </summary>
    public bool IsNearestDefaults { get; }

    /// <summary>
    /// Gets whether the build writes the value (<see cref="ConfigurationBuildOutputAttribute"/>): a configuration that writes
    /// it is an error in the Compile view (what the build sees). For the tools and the build: a generated description doesn't
    /// say it, the run time reads the value like any other.
    /// </summary>
    public bool IsBuildOutput { get; }

    /// <summary>
    /// Gets whether the property is a list of type names (<see cref="ConfigurationTypeNamesAttribute"/> on a list of
    /// strings): written as a string, it is one entry (a type name has a comma), never a comma separated list.
    /// </summary>
    public bool IsTypeNames { get; }

    /// <summary>
    /// Gets the kinds of the configurable types that fill the slots of a <see cref="ConfigurationPropertyKind.SectionKinds"/>
    /// property (<see cref="ConfigurationSectionKindsAttribute.Kinds"/>). Empty for the other kinds.
    /// </summary>
    public ImmutableArray<string> SectionKinds { get; }

    /// <summary>
    /// Gets the JSON Schema of an opaque property (<see cref="ConfigurationSchemaAttribute"/>), if any.
    /// </summary>
    public string? SchemaUri { get; }

    /// <summary>
    /// Gets the summary of the property's Xml documentation, if any: its paragraphs and its lists are
    /// separated by an empty line, an item of a list is a line that starts with "- " or "1. ".
    /// </summary>
    public string? Documentation { get; }

    /// <summary>
    /// For a <see cref="ConfigurationPropertyKind.List"/>: creates the property value from the read items (an
    /// <c>IReadOnlyList&lt;object?&gt;</c>). For a <see cref="ConfigurationPropertyKind.Dictionary"/> and the
    /// <see cref="ConfigurationPropertyKind.Entries"/>: from the read entries
    /// (an <c>IReadOnlyList&lt;KeyValuePair&lt;string, object?&gt;&gt;</c>). Generated: no reflection.
    /// </summary>
    public Func<object, object>? CreateCollection { get; }

    /// <summary>
    /// Gets the default value of a <see cref="ConfigurationPropertyKind.Value"/> property (its initializer), if any: the
    /// <c>default</c> of the JSON Schema.
    /// </summary>
    public object? DefaultValue { get; }

    /// <inheritdoc />
    public override string ToString() => $"{Name} ({Kind})";
}

/// <summary>
/// The values read for a model, by property index (see <see cref="ConfigurationModelDescription.Properties"/>). The
/// creation of the model sets the properties that have a value: the others keep their initializer.
/// </summary>
public sealed class ConfigurationModelValues
{
    readonly object?[] _values;
    readonly bool[] _has;

    internal ConfigurationModelValues( int count )
    {
        _values = new object?[count];
        _has = new bool[count];
    }

    internal void Set( int index, object? value )
    {
        _values[index] = value;
        _has[index] = true;
    }

    /// <summary>
    /// Gets whether the property at this index has been read.
    /// </summary>
    /// <param name="index">The property index.</param>
    /// <returns>True when the property has a value.</returns>
    public bool Has( int index ) => _has[index];

    /// <summary>
    /// Gets the value of the property at this index.
    /// </summary>
    /// <param name="index">The property index.</param>
    /// <returns>The value.</returns>
    public object? this[int index] => _values[index];
}

/// <summary>
/// A secret of a configuration model (see <see cref="ConfigurationModelDescription.GetSecrets"/>).
/// </summary>
/// <param name="Path">The path of the secret in the section of the model (patterns: <c>*</c> for an entry, <c>[*]</c> for an item).</param>
/// <param name="IsOptional">Whether the secret may be missing: a nullable property (the builder writes an optional handle).</param>
/// <param name="DevDefault">The template of its development default (<see cref="ConfigurationDevDefaultAttribute"/>), if any.</param>
public sealed record ConfigurationSecretPath( string Path, bool IsOptional, string? DevDefault );
