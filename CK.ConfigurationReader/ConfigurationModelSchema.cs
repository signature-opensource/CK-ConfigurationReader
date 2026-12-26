using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace CK.Core;

/// <summary>
/// Writes the description of a configuration model (see <see cref="ConfigurationModelDescription"/>) as a JSON Schema
/// (2020-12): what the tools (the configurator's editor, a JSON editor through a <c>$schema</c>) use to complete and check a
/// section.
/// <list type="bullet">
///   <item>A model is an object schema: its properties, <c>required</c>, <c>additionalProperties: false</c> (an unknown key
///   is an error), its documentation in <c>description</c>. A nested model is a <c>$ref</c> to its <c>$defs</c>. Its type
///   is <c>["object", "boolean"]</c>: its section may be <c>true</c> (the model with its defaults) or <c>false</c> (no
///   entry, the default of a nested model).</item>
///   <item>A model with slots (<see cref="ConfigurationSectionKindsAttribute"/>) accepts any other key (<c>additionalProperties</c>
///   is a slot: <c>true</c>, <c>false</c> or an object) and declares the kinds of its slots in <c>x-ck-slots</c>: the
///   slots are checked by their owner (the configurable types of these kinds), the slots property is no key.</item>
///   <item>A model with entries (<see cref="ConfigurationEntriesAttribute"/>): its <c>additionalProperties</c> is the
///   <c>$ref</c> of the entry model and <c>x-ck-entries</c> is <c>true</c>; the entries property is no key.</item>
///   <item>A model whose section has sections below it (<see cref="ConfigurationModelDescription.CanHaveDefaults"/>) accepts a
///   <c>"Defaults"</c> object (<c>x-ck-defaults</c>): the bag of the defaults of the sections below, not described.</item>
///   <item>A value: <c>string</c>, <c>boolean</c>, <c>integer</c>, <c>number</c>; an enum lists its names; a <c>Guid</c>
///   and an <c>Uri</c> are strings of format <c>uuid</c> and <c>uri</c>; a <c>TimeSpan</c> a string with
///   <c>x-ck-format: "timespan"</c> (the .NET constant format: <c>"00:05:00"</c>, <c>"1.00:00:00"</c>; the <c>duration</c>
///   format of JSON Schema is ISO 8601, another syntax).</item>
///   <item>A list is an <c>array</c> (a list of values also accepts a comma separated <c>string</c>); a dictionary an
///   <c>object</c> whose <c>additionalProperties</c> is the model of its entries.</item>
///   <item>The default value of a basic value (its initializer) is its <c>default</c>.</item>
///   <item>An opaque property is a <c>$ref</c> to its schema (an empty schema without one).</item>
///   <item>The CK vocabulary (annotations): <c>x-ck-level</c> (<c>"Compile"</c>, <c>"Init"</c>, <c>"Run"</c>),
///   <c>x-ck-secret</c> and <c>x-ck-perDeployment</c> (<c>true</c> when they apply), <c>x-ck-format</c> (the syntax of a
///   string value that JSON Schema doesn't name: <c>"timespan"</c>, <c>"typeName"</c> for the items of a list of type
///   names, a string being one of them), <c>x-ck-noDefaults</c> (<c>true</c> on a property that a <c>"Defaults"</c> can't
///   set), <c>x-ck-buildOutput</c> (<c>true</c>, with the standard <c>readOnly</c>, on a property that the build writes,
///   never the configuration) and <c>x-ck-nearestDefaults</c> (<c>true</c> on a model or a property that is taken whole from the nearest level
///   that has it).</item>
/// </list>
/// </summary>
public static class ConfigurationModelSchema
{
    /// <summary>
    /// The JSON Schema dialect: 2020-12.
    /// </summary>
    public const string Dialect = "https://json-schema.org/draft/2020-12/schema";

    /// <summary>
    /// Writes the JSON Schema of a model.
    /// </summary>
    /// <param name="description">The model description.</param>
    /// <returns>The JSON Schema.</returns>
    public static JsonObject ToJsonSchema( ConfigurationModelDescription description )
    {
        Throw.CheckNotNullArgument( description );
        var defs = new Dictionary<Type, JsonObject>();
        var root = WriteModel( description, defs, isRoot: true );
        root.Insert( 0, "$schema", Dialect );
        if( defs.Count > 0 )
        {
            var o = new JsonObject();
            foreach( var (t, schema) in defs ) o[DefName( t )] = schema;
            root["$defs"] = o;
        }
        return root;
    }

    static string DefName( Type t ) => t.FullName ?? t.Name;

    static JsonObject WriteModel( ConfigurationModelDescription d, Dictionary<Type, JsonObject> defs, bool isRoot )
    {
        var o = new JsonObject { ["type"] = new JsonArray( "object", "boolean" ) };
        if( d.Documentation != null ) o["description"] = d.Documentation;
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach( var p in d.Properties )
        {
            if( p.Kind is ConfigurationPropertyKind.SectionKinds or ConfigurationPropertyKind.Entries ) continue;
            var s = WriteProperty( p, defs );
            if( p.Documentation != null ) s["description"] = p.Documentation;
            if( p.DefaultValue != null ) s["default"] = ToJson( p.DefaultValue );
            if( p.Level != ConfigurationLevel.Init ) s["x-ck-level"] = p.Level.ToString();
            if( p.IsSecret ) s["x-ck-secret"] = true;
            if( p.DevDefault != null ) s["x-ck-devDefault"] = p.DevDefault;
            if( p.IsPerDeployment ) s["x-ck-perDeployment"] = true;
            if( p.IsBuildOutput )
            {
                s["readOnly"] = true;
                s["x-ck-buildOutput"] = true;
            }
            if( p.IsNoDefaults ) s["x-ck-noDefaults"] = true;
            if( p.IsNearestDefaults ) s["x-ck-nearestDefaults"] = true;
            properties[p.Name] = s;
            if( p.IsRequired ) required.Add( p.Name );
        }
        if( d.CanHaveDefaults ) properties[ConfigurationSectionExtension.DefaultsKey] = DefaultsSchema();
        properties[ConfigurationModelReader.SealedSectionKey] = SealedSectionSchema();
        o["properties"] = properties;
        if( d.IsNearestDefaults ) o["x-ck-nearestDefaults"] = true;
        if( required.Count > 0 ) o["required"] = required;
        if( d.Slots is { } slots )
        {
            o["additionalProperties"] = new JsonObject { ["type"] = new JsonArray( "boolean", "object" ) };
            var kinds = new JsonArray();
            foreach( var k in slots.SectionKinds ) kinds.Add( k );
            o["x-ck-slots"] = kinds;
        }
        else if( d.Entries is { } entries )
        {
            o["additionalProperties"] = Ref( entries.Model!, defs );
            o["x-ck-entries"] = true;
        }
        else
        {
            o["additionalProperties"] = false;
        }
        return o;
    }

    static JsonObject Ref( ConfigurationModelDescription d, Dictionary<Type, JsonObject> defs )
    {
        if( !defs.ContainsKey( d.ModelType ) )
        {
            // Registered before its properties are written: a recursive model refers to itself.
            defs[d.ModelType] = new JsonObject();
            var schema = WriteModel( d, defs, isRoot: false );
            defs[d.ModelType] = schema;
        }
        return new JsonObject { ["$ref"] = $"#/$defs/{DefName( d.ModelType )}" };
    }

    static JsonObject WriteProperty( ConfigurationPropertyDescription p, Dictionary<Type, JsonObject> defs )
    {
        switch( p.Kind )
        {
            case ConfigurationPropertyKind.Value:
                return WriteValue( p.ValueType! );
            case ConfigurationPropertyKind.Model:
                return Ref( p.Model!, defs );
            case ConfigurationPropertyKind.List:
                if( p.Model != null ) return new JsonObject { ["type"] = "array", ["items"] = Ref( p.Model, defs ) };
                if( p.IsTypeNames )
                {
                    // A string is one type name, never a comma separated list.
                    return new JsonObject
                    {
                        ["anyOf"] = new JsonArray( new JsonObject { ["type"] = "array", ["items"] = TypeName() }, TypeName() )
                    };
                }
                return new JsonObject
                {
                    ["anyOf"] = new JsonArray( new JsonObject { ["type"] = "array", ["items"] = WriteValue( p.ValueType! ) },
                                               new JsonObject { ["type"] = "string" } )
                };
            case ConfigurationPropertyKind.Dictionary:
                if( p.Model != null )
                {
                    // The "Defaults" of a dictionary of models holds the defaults of its entries: it is not an entry.
                    return new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            [ConfigurationSectionExtension.DefaultsKey] = DefaultsSchema(),
                            [ConfigurationModelReader.SealedSectionKey] = SealedSectionSchema()
                        },
                        ["additionalProperties"] = Ref( p.Model, defs )
                    };
                }
                return new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject { [ConfigurationModelReader.SealedSectionKey] = SealedSectionSchema() },
                    ["additionalProperties"] = WriteValue( p.ValueType! )
                };
            default:
                return p.SchemaUri != null ? new JsonObject { ["$ref"] = p.SchemaUri } : new JsonObject();
        }
    }

    static JsonObject TypeName() => new JsonObject { ["type"] = "string", ["x-ck-format"] = "typeName" };

    static JsonObject DefaultsSchema() => new JsonObject
    {
        ["type"] = "object",
        ["description"] = "The defaults of the sections below: a key is looked up in its section, then in the \"Defaults\" of its ancestors (the nearest wins).",
        ["x-ck-defaults"] = true
    };

    static JsonObject SealedSectionSchema() => new JsonObject
    {
        ["type"] = "boolean",
        ["description"] = "In a \"Defaults\" only: true to seal this section, a nearer level (the own section, a nearer \"Defaults\") can't redefine it.",
        ["x-ck-sealedSection"] = true
    };

    static JsonObject WriteValue( Type t )
    {
        // A secret value is a string in a file: its handle is the configurator's (x-ck-secret).
        if( t == typeof( string ) || t == typeof( ConfigurationSecretValue ) ) return new JsonObject { ["type"] = "string" };
        if( t == typeof( TimeSpan ) ) return new JsonObject { ["type"] = "string", ["x-ck-format"] = "timespan" };
        if( t == typeof( bool ) ) return new JsonObject { ["type"] = "boolean" };
        if( t == typeof( int ) || t == typeof( long ) ) return new JsonObject { ["type"] = "integer" };
        if( t == typeof( double ) || t == typeof( decimal ) ) return new JsonObject { ["type"] = "number" };
        if( t == typeof( Guid ) ) return new JsonObject { ["type"] = "string", ["format"] = "uuid" };
        if( t == typeof( Uri ) ) return new JsonObject { ["type"] = "string", ["format"] = "uri" };
        if( t.IsEnum )
        {
            var names = new JsonArray();
            foreach( var n in Enum.GetNames( t ) ) names.Add( n );
            return new JsonObject { ["type"] = "string", ["enum"] = names };
        }
        return new JsonObject();
    }

    // A basic value as it is written in a configuration (the invariant culture).
    static JsonNode ToJson( object value ) => value switch
    {
        bool b => JsonValue.Create( b ),
        int i => JsonValue.Create( i ),
        long l => JsonValue.Create( l ),
        double d => JsonValue.Create( d ),
        decimal m => JsonValue.Create( m ),
        TimeSpan t => JsonValue.Create( t.ToString( "c", System.Globalization.CultureInfo.InvariantCulture ) ),
        _ => JsonValue.Create( value.ToString() )!
    };
}
