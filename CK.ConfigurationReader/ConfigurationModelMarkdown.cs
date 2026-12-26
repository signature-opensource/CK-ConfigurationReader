using Microsoft.Extensions.Configuration;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CK.Core;

/// <summary>
/// Writes a model instance as a Markdown table (its keys and their values), for the documents that describe an
/// application (the "architecture.md" of a host). Uses reflection: for the tools and the App builder, not for the run time.
/// </summary>
public static class ConfigurationModelMarkdown
{
    // The slots of a nested model are their keys (not their sections), an opaque section is its content.
    static readonly JsonSerializerOptions _json = new JsonSerializerOptions { WriteIndented = false, Converters = { new SlotsConverter(), new SectionConverter() } };

    /// <summary>
    /// Writes the table of a model: one row per property, its value, "(default)" when the configuration doesn't write it.
    /// A secret is never written (only its presence), nor a value that the build writes
    /// (<see cref="ConfigurationPropertyDescription.IsBuildOutput"/>).
    /// </summary>
    /// <param name="b">The target builder.</param>
    /// <param name="description">The description of the model.</param>
    /// <param name="model">The model instance.</param>
    /// <param name="writtenKeys">The keys that the configuration writes (case insensitive). Null when unknown: no mark.</param>
    /// <param name="compileView">
    /// True to write the <see cref="ConfigurationLevel.Compile"/> properties only (the Compile view of a model, what the
    /// build sees: see <see cref="ConfigurationModelReader"/>), and a nested model that has Compile properties.
    /// </param>
    /// <returns>The builder.</returns>
    public static StringBuilder AppendTable( StringBuilder b,
                                             ConfigurationModelDescription description,
                                             object model,
                                             IEnumerable<string>? writtenKeys,
                                             bool compileView = false )
    {
        Throw.CheckNotNullArgument( b );
        Throw.CheckNotNullArgument( description );
        Throw.CheckNotNullArgument( model );
        var written = writtenKeys != null ? new HashSet<string>( writtenKeys, StringComparer.OrdinalIgnoreCase ) : null;
        b.Append( "| Key | Value |" ).AppendLine().Append( "|---|---|" ).AppendLine();
        foreach( var p in description.Properties )
        {
            if( p.IsBuildOutput ) continue;
            if( compileView && p.Level != ConfigurationLevel.Compile && !(p.Kind == ConfigurationPropertyKind.Model && p.Model != null && HasCompile( p.Model, [] )) )
            {
                continue;
            }
            var value = model.GetType().GetProperty( p.Name )?.GetValue( model );
            b.Append( "| " ).Append( p.Name ).Append( " | " ).Append( Escape( Format( p, value ) ) );
            if( written != null && !written.Contains( p.Name ) ) b.Append( " *(default)*" );
            b.Append( " |" ).AppendLine();
        }
        return b;
    }

    static string Format( ConfigurationPropertyDescription p, object? value )
    {
        // A handle shows the name of its secret (and that it has a development default, never its value); a value of a
        // secret type is never written, declared or not.
        // The slots: their keys, a disabled one marked.
        if( value is ConfigurationSlots slots )
        {
            return slots.Count == 0
                    ? "*(none)*"
                    : string.Join( ", ", slots.Keys.Select( k => IsOff( slots, k ) ? $"`{k}` (off)" : $"`{k}`" ) );
        }
        // The entries: their names (each one is a model of its own).
        if( p.Kind == ConfigurationPropertyKind.Entries && value is IDictionary entries )
        {
            return entries.Count == 0 ? "*(none)*" : string.Join( ", ", entries.Keys.Cast<object>().Select( k => $"`{k}`" ) );
        }
        if( value is ConfigurationSecretValue secret )
        {
            if( secret.SecretName == null ) return "*(secret)*";
            var handle = $"`{(secret.IsOptional ? ConfigurationSecret.OptionalHandleKey : ConfigurationSecret.HandleKey)}:{secret.SecretName}`";
            return secret.HasDevDefault ? handle + " (with a development default)" : handle;
        }
        if( p.IsSecret ) return value == null ? "*(none)*" : "*(secret)*";
        // A nested model (or a list or a dictionary of them) is written as JSON: never when it holds a secret.
        if( value != null && p.Model != null && HasSecret( p.Model, [] ) ) return "*(contains secrets)*";
        return value switch
        {
            null => "*(none)*",
            string s => $"`{s}`",
            Uri u => $"`{u}`",
            bool v => v ? "`true`" : "`false`",
            Enum e => $"`{e}`",
            IFormattable f when p.Kind == ConfigurationPropertyKind.Value => $"`{f.ToString( null, CultureInfo.InvariantCulture )}`",
            IEnumerable e when p.Kind == ConfigurationPropertyKind.List && p.Model == null
                => e.Cast<object?>().Any() ? string.Join( ", ", e.Cast<object?>().Select( v => $"`{Convert.ToString( v, CultureInfo.InvariantCulture )}`" ) ) : "*(empty)*",
            _ => $"`{JsonSerializer.Serialize( value, value.GetType(), _json )}`"
        };
    }

    static bool IsOff( ConfigurationSlots slots, string key ) => string.Equals( slots.TryGetSlot( key )!.Value, "false", StringComparison.OrdinalIgnoreCase );

    // The slots in the JSON of a nested model: the array of their keys, a disabled one marked.
    sealed class SlotsConverter : JsonConverter<ConfigurationSlots>
    {
        public override ConfigurationSlots Read( ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options ) => throw new NotSupportedException();

        public override void Write( Utf8JsonWriter writer, ConfigurationSlots value, JsonSerializerOptions options )
        {
            writer.WriteStartArray();
            foreach( var k in value.Keys ) writer.WriteStringValue( IsOff( value, k ) ? $"{k} (off)" : k );
            writer.WriteEndArray();
        }
    }

    // An opaque section (an IConfiguration): its content as JSON, not the section object (its key, its path, its value).
    // The values of a configuration are strings; children named "0", "1"... are an array.
    sealed class SectionConverter : JsonConverter<IConfiguration>
    {
        public override bool CanConvert( Type typeToConvert ) => typeof( IConfiguration ).IsAssignableFrom( typeToConvert );

        public override IConfiguration Read( ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options ) => throw new NotSupportedException();

        public override void Write( Utf8JsonWriter writer, IConfiguration value, JsonSerializerOptions options ) => WriteContent( writer, value );

        static void WriteContent( Utf8JsonWriter writer, IConfiguration c )
        {
            var children = c.GetChildren().ToList();
            if( children.Count == 0 )
            {
                if( c is IConfigurationSection { Value: string v } ) writer.WriteStringValue( v );
                else writer.WriteNullValue();
            }
            else if( IsArray( children ) )
            {
                writer.WriteStartArray();
                foreach( var child in children.OrderBy( x => int.Parse( x.Key, CultureInfo.InvariantCulture ) ) ) WriteContent( writer, child );
                writer.WriteEndArray();
            }
            else
            {
                writer.WriteStartObject();
                foreach( var child in children )
                {
                    writer.WritePropertyName( child.Key );
                    WriteContent( writer, child );
                }
                writer.WriteEndObject();
            }
        }

        static bool IsArray( List<IConfigurationSection> children )
        {
            var indexes = new HashSet<int>();
            foreach( var child in children )
            {
                if( !int.TryParse( child.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var i ) || i >= children.Count || !indexes.Add( i ) ) return false;
            }
            return true;
        }
    }

    static bool HasCompile( ConfigurationModelDescription d, HashSet<Type> visited )
    {
        if( !visited.Add( d.ModelType ) ) return false;
        return d.Properties.Any( p => p.Level == ConfigurationLevel.Compile || (p.Kind == ConfigurationPropertyKind.Model && p.Model != null && HasCompile( p.Model, visited )) );
    }

    static bool HasSecret( ConfigurationModelDescription d, HashSet<Type> visited )
    {
        if( !visited.Add( d.ModelType ) ) return false;
        return d.Properties.Any( p => p.IsSecret || (p.Model != null && HasSecret( p.Model, visited )) );
    }

    // A table cell: no pipe, no new line.
    static string Escape( string s ) => s.Replace( "|", "\\|" ).Replace( "\r", "" ).Replace( "\n", " " );
}
