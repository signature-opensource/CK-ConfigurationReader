using System;
using System.Collections.Generic;
using System.Linq;

namespace CK.Core;

/// <summary>
/// Computes the effective section of a model: the keys and the values that <see cref="ConfigurationModelReader"/> takes
/// from the layers of a section, as one section. It is for the tools that show or analyze a section and not its model: an
/// application reads the model.
/// <para>
/// The rules are the ones of the reader: a value, a list and an opaque section are the ones of the nearest layer, a nested
/// model is combined key by key, a dictionary and the entries of a model entry by entry, a
/// <c>DefaultsMode.None</c> property is the one of the own section only, a <c>DefaultsMode.Nearest</c> model (or property) is
/// the one of the nearest layer. The keys that the model
/// doesn't describe are the options of its owner: they are combined by their structure (an object key by key, a list as a
/// whole). When the model has slots, they are its slots: the ones of the own section only (each one has its own layers).
/// </para>
/// <para>
/// Nothing is checked here (an unknown key, a sealed section that is redefined, a missing required key): the reading of the
/// model reports the errors.
/// </para>
/// </summary>
public static class ConfigurationEffectiveSection
{
    /// <summary>
    /// Gets the effective section of a model.
    /// <para>
    /// Its path (and the ones of its keys) is <paramref name="path"/>, whatever the layer that has the value: the layer of a
    /// value is the nearest one that has its relative path. The section is detached: it has no <c>"Defaults"</c> above it, its
    /// values are already there.
    /// </para>
    /// </summary>
    /// <param name="description">The model description.</param>
    /// <param name="layers">
    /// The section, then the sections of the levels above it, the nearest first (see
    /// <see cref="ConfigurationModelReader.GetSectionAndDefaults"/>). A null layer has no section.
    /// </param>
    /// <param name="path">The configuration path of the own section.</param>
    /// <returns>
    /// The effective section, without the reserved keys (<see cref="ConfigurationModelReader.IsReservedKey(string)"/>). Null when
    /// no layer has the section. A nearest <c>false</c> is kept: a section (or a nested one) whose value is false.
    /// </returns>
    public static ImmutableConfigurationSection? Get( ConfigurationModelDescription description,
                                                     IReadOnlyList<ImmutableConfigurationSection?> layers,
                                                     string path )
    {
        Throw.CheckNotNullArgument( description );
        Throw.CheckNotNullArgument( layers );
        Throw.CheckNotNullOrEmptyArgument( path );
        if( layers.All( l => l == null ) ) return null;
        var result = new MutableConfigurationSection( path );
        AddModel( result, description, layers );
        return new ImmutableConfigurationSection( result );
    }

    static void AddModel( MutableConfigurationSection target, ConfigurationModelDescription d, IReadOnlyList<ImmutableConfigurationSection?> layers )
    {
        if( d.IsNearestDefaults ) layers = ConfigurationModelReader.KeepNearest( layers );
        // The nearest scalar wins, except true: a section with its defaults.
        if( AddScalar( target, layers ) ) return;
        foreach( var key in Keys( layers ) )
        {
            var sub = Sub( layers, key );
            var p = d.Find( key );
            if( p == null )
            {
                // The slots and the entries that can't have defaults are the ones of the own section.
                if( d.Slots != null || d.Entries?.IsNoDefaults == true )
                {
                    if( sub[0] == null ) continue;
                    sub = [sub[0]];
                }
                else if( d.Entries?.IsNearestDefaults == true ) sub = ConfigurationModelReader.KeepNearest( sub );
                var child = target.GetMutableSection( key );
                if( d.Entries != null ) AddModel( child, d.Entries.Model!, sub );
                else AddUndescribed( child, sub );
                continue;
            }
            if( p.IsNoDefaults )
            {
                if( sub[0] == null ) continue;
                sub = [sub[0]];
            }
            else if( p.IsNearestDefaults ) sub = ConfigurationModelReader.KeepNearest( sub );
            var property = target.GetMutableSection( key );
            switch( p.Kind )
            {
                case ConfigurationPropertyKind.Model:
                    AddModel( property, p.Model!, sub );
                    break;
                case ConfigurationPropertyKind.Dictionary:
                    if( AddScalar( property, sub ) ) break;
                    foreach( var name in Keys( sub ) )
                    {
                        var entry = Sub( sub, name );
                        if( p.Model != null ) AddModel( property.GetMutableSection( name ), p.Model, entry );
                        else Copy( property.GetMutableSection( name ), Nearest( entry ) );
                    }
                    EnsureExists( property );
                    break;
                default:
                    // A value (a secret handle is an object), a list, an opaque section.
                    Copy( property, Nearest( sub ) );
                    break;
            }
        }
        EnsureExists( target );
    }

    // No description: an object is combined key by key, anything else is the one of the nearest layer.
    static void AddUndescribed( MutableConfigurationSection target, IReadOnlyList<ImmutableConfigurationSection?> layers )
    {
        if( AddScalar( target, layers ) ) return;
        var nearest = Nearest( layers );
        if( IsWhole( nearest ) )
        {
            Copy( target, nearest );
            return;
        }
        // A list (or a handle) of a farther layer doesn't complete an object.
        var objects = layers.Select( l => l != null && IsWhole( l ) ? null : l ).ToArray();
        foreach( var key in Keys( objects ) ) AddUndescribed( target.GetMutableSection( key ), Sub( objects, key ) );
        EnsureExists( target );
    }

    // Adds the nearest scalar and returns true. "true" is a section with its defaults: the layers complete it.
    static bool AddScalar( MutableConfigurationSection target, IReadOnlyList<ImmutableConfigurationSection?> layers )
    {
        var value = Nearest( layers ).Value;
        if( string.IsNullOrEmpty( value ) ) return false;
        if( bool.TryParse( value, out var b ) && b && Keys( layers ).Count > 0 ) return false;
        target.Value = value;
        return true;
    }

    // A list, or the handle of a secret.
    static bool IsWhole( ImmutableConfigurationSection s )
    {
        var children = s.GetChildren();
        return children.Count > 0
               && (children.All( c => int.TryParse( c.Key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _ ) )
                   || children.Any( c => c.Key.Equals( ConfigurationSecret.HandleKey, StringComparison.OrdinalIgnoreCase )
                                         || c.Key.Equals( ConfigurationSecret.OptionalHandleKey, StringComparison.OrdinalIgnoreCase ) ));
    }

    static ImmutableConfigurationSection Nearest( IReadOnlyList<ImmutableConfigurationSection?> layers ) => layers.First( l => l != null )!;

    static ImmutableConfigurationSection?[] Sub( IReadOnlyList<ImmutableConfigurationSection?> layers, string key )
        => layers.Select( l => l?.TryGetSection( key ) ).ToArray();

    // The keys of the layers, in the order of their first appearance (the nearest layer first), without the reserved ones.
    static List<string> Keys( IReadOnlyList<ImmutableConfigurationSection?> layers )
    {
        var keys = new List<string>();
        foreach( var l in layers )
        {
            if( l == null ) continue;
            foreach( var c in l.GetChildren() )
            {
                if( !ConfigurationModelReader.IsReservedKey( c.Key ) && !keys.Contains( c.Key, StringComparer.OrdinalIgnoreCase ) ) keys.Add( c.Key );
            }
        }
        return keys;
    }

    static void Copy( MutableConfigurationSection target, ImmutableConfigurationSection source )
    {
        var children = source.GetChildren();
        if( children.Count == 0 ) target.Value = source.Value ?? "";
        else foreach( var c in children ) Copy( target.GetMutableSection( c.Key ), c );
    }

    // An empty object is an empty value (as the .NET configuration represents it).
    static void EnsureExists( MutableConfigurationSection s )
    {
        if( s.GetMutableChildren().Count == 0 && s.Value == null ) s.Value = "";
    }
}
