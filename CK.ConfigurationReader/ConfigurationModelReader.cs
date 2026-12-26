using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CK.Core;

/// <summary>
/// Reads a configuration model (see <see cref="IConfigurationModel"/>) from the layers of its section: the section
/// itself, then the sections that hold its defaults, the nearest first. With <c>allowDefaults</c>, the layers are found
/// from an anchor (the section the caller reads from) and a path: <c>anchor:path</c>, then the <c>path</c> in the
/// <c>"Defaults"</c> of each ancestor of the anchor, the nearest first (see <see cref="GetSectionAndDefaults"/>).
/// <list type="bullet">
///   <item><b>Key by key:</b> each property is the value of the nearest layer that has its key; a nested model is read
///   key by key from the layers of its key; a dictionary entry by entry (the union of the entries of the layers), each
///   entry key by key; a list as a whole (the nearest layer that has it). A list of values also accepts a comma separated
///   string (as <c>ReadStringArray</c> of CK.Configuration).</item>
///   <item><b>Nearest:</b> a model (or a property) whose <c>DefaultsMode</c> is <c>Nearest</c> is read from the nearest layer
///   that has its section only: the farther ones don't complete it.</item>
///   <item><b>The own section only is checked:</b> an unknown key of the section is a problem; an unread key of a layer above
///   (a <c>"Defaults"</c>) is found by the <see cref="ConfigurationAccessTracker"/> at the end of the readings, once.
///   <c>"Defaults"</c> is a reserved key at any level: never a model key, never unknown, never a slot.</item>
///   <item><b>A sealed section</b> (<c>"SealedSection": true</c>, <see cref="SealedSectionKey"/>, a reserved key at any
///   level too) of a <c>"Defaults"</c> can't be redefined by a nearer level: a section or a value at the same path in a
///   nearer level (the own section, a nearer <c>"Defaults"</c>) is an error (see <see cref="CheckSealedSections"/>). The
///   farther levels still combine with it. Elsewhere (nothing is nearer than the own section) it seals nothing: an
///   error.</item>
///   <item><b>The slots</b> (<see cref="ConfigurationSectionKindsAttribute"/>) of a model receive the keys of its own section that it
///   doesn't describe: they are not unknown, the owner of the model reads them.</item>
///   <item><b>The entries</b> (<see cref="ConfigurationEntriesAttribute"/>) of a model are the keys of its section that it
///   doesn't describe, each one read as the entry model: entry by entry from the layers (the union of their entries), each
///   entry key by key, as a dictionary of models. Read on the own section only with <c>DefaultsMode.None</c>.</item>
///   <item><b>Every error is collected</b> in the <see cref="UserMessageCollector"/>: an unknown key of the section, a
///   missing required key, a value that can't be converted (the invariant culture), then the
///   <see cref="IConfigurationModel.Validate(IConfigurationValidationContext)"/> of the model.</item>
///   <item><b>Fail closed:</b> when an error has been collected, there is no model.</item>
/// </list>
/// </summary>
public static class ConfigurationModelReader
{
    /// <summary>
    /// The reserved key that seals a section of a <c>"Defaults"</c>: <c>"SealedSection": true</c> forbids any redefinition
    /// of the section by a nearer level (see <see cref="CheckSealedSections"/>). Like
    /// <see cref="ConfigurationSectionExtension.DefaultsKey"/>, it is reserved at any level: never a model key, a slot or
    /// an entry. Outside a <c>"Defaults"</c> it is an error (it seals nothing).
    /// </summary>
    public const string SealedSectionKey = "SealedSection";

    /// <summary>
    /// Reads a model from the layers of its section. Its description is built by reflection
    /// (<see cref="ConfigurationModelDescription.Get(Type)"/>): for the tools and the tests.
    /// </summary>
    /// <typeparam name="T">The model type.</typeparam>
    /// <param name="layers">The section, then the sections of the levels above it, the nearest first. A null (or empty) layer has no value.</param>
    /// <param name="path">The configuration path of the model's section (for the messages when no layer has the section).</param>
    /// <param name="collector">The collector of the messages.</param>
    /// <param name="model">The model, or null when an error has been collected.</param>
    /// <param name="reservedKeys">The keys of the section that are not the model's (the options of its owner): not unknown.</param>
    /// <returns>True on success, false on error (the errors are in the collector).</returns>
    public static bool TryRead<T>( IReadOnlyList<ImmutableConfigurationSection?> layers,
                                   string path,
                                   UserMessageCollector collector,
                                   out T? model,
                                   IEnumerable<string>? reservedKeys = null ) where T : class
    {
        var o = TryRead( ConfigurationModelDescription.Get( typeof( T ) ), layers, path, collector, reservedKeys );
        model = (T?)o;
        return o != null;
    }

    /// <summary>
    /// Reads a model from its section only (no layers above it).
    /// </summary>
    /// <typeparam name="T">The model type.</typeparam>
    /// <param name="section">The section. Null when the configuration has no section (the model has only its defaults).</param>
    /// <param name="path">The configuration path of the model's section.</param>
    /// <param name="collector">The collector of the messages.</param>
    /// <param name="model">The model, or null when an error has been collected.</param>
    /// <returns>True on success, false on error (the errors are in the collector).</returns>
    public static bool TryRead<T>( ImmutableConfigurationSection? section,
                                   string path,
                                   UserMessageCollector collector,
                                   out T? model ) where T : class
    {
        return TryRead( [section], path, collector, out model );
    }

    /// <summary>
    /// Reads a model from the layers of its section, by its description (the tools: the model type is not known at
    /// compile time).
    /// </summary>
    /// <param name="description">The model description.</param>
    /// <param name="layers">The section, then the sections of the levels above it, the nearest first.</param>
    /// <param name="path">The configuration path of the model's section.</param>
    /// <param name="collector">The collector of the messages.</param>
    /// <param name="reservedKeys">The keys of the section that are not the model's (the options of its owner): not unknown.</param>
    /// <param name="lenient">
    /// True to report an unknown key and a value that can't be read (a wrong type, an unknown enum name) as warnings: such a
    /// key keeps its default. A missing required key, a value that the levels above can't set
    /// (<c>DefaultsMode.None</c>) and the errors of the model's <see cref="IConfigurationModel.Validate"/>
    /// remain errors. For a configuration that tolerates its warnings (the "#Dev" environment of a party).
    /// </param>
    /// <param name="compileView">
    /// True to read the <see cref="ConfigurationLevel.Compile"/> view of the model: what the build sees. Only the
    /// <see cref="ConfigurationLevel.Compile"/> properties are read (and the content of a <see cref="ConfigurationLevel.Compile"/>
    /// property); the others keep their default, and a missing required one is not an error. A nested model is entered
    /// for its own <see cref="ConfigurationLevel.Compile"/> properties; a list or a dictionary is read as a whole when it is
    /// <see cref="ConfigurationLevel.Compile"/>. An unknown key is still a problem, and a value that the build writes
    /// (<see cref="ConfigurationPropertyDescription.IsBuildOutput"/>) is an error at any level. The view is not validated
    /// (<see cref="IConfigurationModel.Validate"/> would see the defaults of the other values): the model is validated where
    /// it is read whole.
    /// </param>
    /// <param name="tracker">The tracker of the accesses, if any: the sections the values are taken from.</param>
    /// <returns>The model, or null when an error has been collected.</returns>
    public static object? TryRead( ConfigurationModelDescription description,
                                   IReadOnlyList<ImmutableConfigurationSection?> layers,
                                   string path,
                                   UserMessageCollector collector,
                                   IEnumerable<string>? reservedKeys = null,
                                   bool lenient = false,
                                   bool compileView = false,
                                   ConfigurationAccessTracker? tracker = null )
    {
        Throw.CheckNotNullArgument( description );
        Throw.CheckNotNullArgument( layers );
        Throw.CheckNotNullArgument( collector );
        int errorCount = collector.ErrorCount;
        var reserved = reservedKeys != null ? new HashSet<string>( reservedKeys, StringComparer.OrdinalIgnoreCase ) : null;
        var model = ReadModel( description, layers, path, new Reading( collector, lenient, compileView, tracker ), inCompile: false, reserved, owner: layers.Count > 0 ? layers[0] : null );
        return collector.ErrorCount == errorCount ? model : null;
    }

    /// <summary>
    /// Reads the <see cref="ConfigurationLevel.Compile"/> view of a model from the layers of its section: what the build
    /// sees (see the <c>compileView</c> parameter of <see cref="TryRead(ConfigurationModelDescription, IReadOnlyList{ImmutableConfigurationSection?}, string, UserMessageCollector, IEnumerable{string}?, bool, bool, ConfigurationAccessTracker?)"/>).
    /// Its description is built by reflection (<see cref="ConfigurationModelDescription.Get(Type)"/>).
    /// </summary>
    /// <typeparam name="T">The model type.</typeparam>
    /// <param name="layers">The section, then the sections of the levels above it, the nearest first.</param>
    /// <param name="path">The configuration path of the model's section.</param>
    /// <param name="collector">The collector of the messages.</param>
    /// <param name="model">The model, or null when an error has been collected.</param>
    /// <param name="reservedKeys">The keys of the section that are not the model's (the options of its owner): not unknown.</param>
    /// <returns>True on success, false on error (the errors are in the collector).</returns>
    public static bool TryReadCompileView<T>( IReadOnlyList<ImmutableConfigurationSection?> layers,
                                              string path,
                                              UserMessageCollector collector,
                                              out T? model,
                                              IEnumerable<string>? reservedKeys = null ) where T : class
    {
        var o = TryRead( ConfigurationModelDescription.Get( typeof( T ) ), layers, path, collector, reservedKeys, compileView: true );
        model = (T?)o;
        return o != null;
    }

    /// <summary>
    /// Reads a model from the section at <paramref name="path"/> below an anchor, by its description. With
    /// <paramref name="allowDefaults"/>, the <c>"Defaults"</c> of the ancestors of the anchor complete it (see
    /// <see cref="GetSectionAndDefaults"/>): <c>TryRead( d, party, "HttpEndpoint", ... )</c> finds <c>"Urls"</c> in
    /// <c>"AppIdentity:Defaults:HttpEndpoint:Urls"</c> when the party is <c>"AppIdentity:Local"</c>.
    /// </summary>
    /// <param name="description">The model description.</param>
    /// <param name="anchor">The section the caller reads from (with its lookup parents: the configuration of the host).</param>
    /// <param name="path">The path of the model's section below the anchor.</param>
    /// <param name="collector">The collector of the messages.</param>
    /// <param name="allowDefaults">True to complete the section with the <c>"Defaults"</c> above the anchor.</param>
    /// <param name="tracker">The tracker of the accesses, if any: the sections the values are taken from.</param>
    /// <param name="reservedKeys">The keys of the section that are not the model's (the options of its owner): not unknown.</param>
    /// <param name="lenient">See <see cref="TryRead(ConfigurationModelDescription, IReadOnlyList{ImmutableConfigurationSection?}, string, UserMessageCollector, IEnumerable{string}?, bool, bool, ConfigurationAccessTracker?)"/>.</param>
    /// <param name="compileView">See <see cref="TryRead(ConfigurationModelDescription, IReadOnlyList{ImmutableConfigurationSection?}, string, UserMessageCollector, IEnumerable{string}?, bool, bool, ConfigurationAccessTracker?)"/>.</param>
    /// <returns>The model, or null when an error has been collected.</returns>
    public static object? TryRead( ConfigurationModelDescription description,
                                   ImmutableConfigurationSection anchor,
                                   string path,
                                   UserMessageCollector collector,
                                   bool allowDefaults,
                                   ConfigurationAccessTracker? tracker = null,
                                   IEnumerable<string>? reservedKeys = null,
                                   bool lenient = false,
                                   bool compileView = false )
    {
        Throw.CheckNotNullArgument( description );
        Throw.CheckNotNullArgument( anchor );
        Throw.CheckNotNullOrEmptyArgument( path );
        Throw.CheckNotNullArgument( collector );
        int errorCount = collector.ErrorCount;
        // The sealed sections of the path and of its prefixes are checked here.
        var layers = GetSectionAndDefaults( anchor, path, allowDefaults, collector, tracker );
        var reserved = reservedKeys != null ? new HashSet<string>( reservedKeys, StringComparer.OrdinalIgnoreCase ) : null;
        var model = ReadModel( description,
                               layers,
                               ConfigurationPath.Combine( anchor.Path, path ),
                               new Reading( collector, lenient, compileView, tracker ),
                               inCompile: false,
                               reserved,
                               owner: layers[0] ?? anchor.GetSection( path ),
                               sealedChecked: true );
        return collector.ErrorCount == errorCount ? model : null;
    }

    /// <summary>
    /// Reads a model from the section at <paramref name="path"/> below an anchor (see
    /// <see cref="TryRead(ConfigurationModelDescription, ImmutableConfigurationSection, string, UserMessageCollector, bool, ConfigurationAccessTracker?, IEnumerable{string}?, bool, bool, ConfigurationAccessTracker?)"/>).
    /// Its description is built by reflection (<see cref="ConfigurationModelDescription.Get(Type)"/>): for the tools and the tests.
    /// </summary>
    /// <typeparam name="T">The model type.</typeparam>
    /// <param name="anchor">The section the caller reads from.</param>
    /// <param name="path">The path of the model's section below the anchor.</param>
    /// <param name="collector">The collector of the messages.</param>
    /// <param name="allowDefaults">True to complete the section with the <c>"Defaults"</c> above the anchor.</param>
    /// <param name="model">The model, or null when an error has been collected.</param>
    /// <param name="tracker">The tracker of the accesses, if any.</param>
    /// <returns>True on success, false on error (the errors are in the collector).</returns>
    public static bool TryRead<T>( ImmutableConfigurationSection anchor,
                                   string path,
                                   UserMessageCollector collector,
                                   bool allowDefaults,
                                   out T? model,
                                   ConfigurationAccessTracker? tracker = null ) where T : class
    {
        var o = TryRead( ConfigurationModelDescription.Get( typeof( T ) ), anchor, path, collector, allowDefaults, tracker );
        model = (T?)o;
        return o != null;
    }

    /// <summary>
    /// Gets the layers of the section at <paramref name="path"/> below an anchor: the section itself (null when it
    /// doesn't exist), then, with <paramref name="allowDefaults"/>, the <paramref name="path"/> in the
    /// <see cref="ConfigurationSectionExtension.DefaultsKey"/> section of each ancestor of the anchor that has it, the
    /// nearest first (as <see cref="ConfigurationSectionExtension.TryResolveSection(ImmutableConfigurationSection, string)"/>:
    /// the "Defaults" of the anchor itself holds the defaults of the sections below it, not of the anchor's keys).
    /// </summary>
    /// <param name="anchor">The section the caller reads from.</param>
    /// <param name="path">The path below the anchor.</param>
    /// <param name="allowDefaults">False to get the section only.</param>
    /// <param name="collector">
    /// When not null, the sealed sections (see <see cref="CheckSealedSections"/>) of the path and of each of its prefixes are
    /// checked: an error is collected for each redefinition (the layers are returned anyway).
    /// </param>
    /// <param name="tracker">The tracker of the accesses, if any: the checked <see cref="SealedSectionKey"/> are accessed.</param>
    /// <returns>The layers: the first one is the section (or null), the others are not null.</returns>
    public static IReadOnlyList<ImmutableConfigurationSection?> GetSectionAndDefaults( ImmutableConfigurationSection anchor,
                                                                                       string path,
                                                                                       bool allowDefaults,
                                                                                       UserMessageCollector? collector = null,
                                                                                       ConfigurationAccessTracker? tracker = null )
    {
        Throw.CheckNotNullArgument( anchor );
        Throw.CheckNotNullOrEmptyArgument( path );
        if( !allowDefaults ) return [anchor.TryGetSection( path )];
        // The "Defaults" above the anchor (LookupAllSectionWithDistance goes from the root down): the nearest first.
        var defaults = new List<ImmutableConfigurationSection>();
        foreach( var (d, distance) in anchor.LookupAllSectionWithDistance( ConfigurationSectionExtension.DefaultsKey ) )
        {
            if( distance > 0 ) defaults.Add( d );
        }
        defaults.Reverse();
        if( collector != null )
        {
            // A seal on a prefix covers the path: "HttpEndpoint" sealed forbids a nearer "HttpEndpoint:InProcess".
            int idx = 0;
            while( (idx = path.IndexOf( ':', idx )) > 0 )
            {
                CheckSealedSections( Levels( anchor, path.Substring( 0, idx ), defaults ), collector, tracker );
                ++idx;
            }
            var levels = Levels( anchor, path, defaults );
            CheckSealedSections( levels, collector, tracker );
            return levels;
        }
        return Levels( anchor, path, defaults );

        static IReadOnlyList<ImmutableConfigurationSection?> Levels( ImmutableConfigurationSection anchor,
                                                                    string path,
                                                                    List<ImmutableConfigurationSection> defaults )
        {
            var layers = new List<ImmutableConfigurationSection?>( defaults.Count + 1 ) { anchor.TryGetSection( path ) };
            foreach( var d in defaults )
            {
                if( d.TryGetSection( path ) is { } found ) layers.Add( found );
            }
            return layers;
        }
    }

    /// <summary>
    /// Checks the sealed sections of the levels of a section (the nearest first): a level whose
    /// <see cref="SealedSectionKey"/> is true can't be redefined by a nearer level; a section or a value at the same path
    /// in a nearer level (a value counts: the declaration is final, its activation included) is an error. A
    /// <see cref="SealedSectionKey"/> that is not a boolean is an error, and so is one on a level that is not in a
    /// <c>"Defaults"</c> (the own section: nothing is nearer, it seals nothing). The checked keys are accessed for the
    /// tracker.
    /// <para>
    /// The readings of this reader check the levels of every section they read; a hand reader checks them with
    /// <see cref="GetSectionAndDefaults"/> and a collector, or with this method.
    /// </para>
    /// </summary>
    /// <param name="levels">The levels of a section, the nearest first (a null level has no section).</param>
    /// <param name="collector">The collector of the errors.</param>
    /// <param name="tracker">The tracker of the accesses, if any.</param>
    /// <returns>True when no sealed section is redefined, false when an error has been collected.</returns>
    public static bool CheckSealedSections( IReadOnlyList<ImmutableConfigurationSection?> levels,
                                            UserMessageCollector collector,
                                            ConfigurationAccessTracker? tracker = null )
    {
        Throw.CheckNotNullArgument( levels );
        Throw.CheckNotNullArgument( collector );
        bool success = true;
        for( int i = 0; i < levels.Count; ++i )
        {
            if( levels[i]?.TryGetSection( SealedSectionKey ) is not { } seal ) continue;
            tracker?.Track( seal );
            if( !IsInDefaults( levels[i]!.Path ) )
            {
                collector.Error( $"'{seal.Path}' seals nothing: only a section of a \"{ConfigurationSectionExtension.DefaultsKey}\" can be sealed (a nearer level can't redefine it)." );
                success = false;
                continue;
            }
            if( !bool.TryParse( seal.Value, out var isSealed ) )
            {
                collector.Error( $"'{seal.Path}' must be true or false." );
                success = false;
                continue;
            }
            if( !isSealed ) continue;
            for( int j = 0; j < i; ++j )
            {
                if( levels[j] is { } nearer && (nearer.Value != null || nearer.HasChildren) )
                {
                    collector.Error( $"'{nearer.Path}' can't be set here: '{levels[i]!.Path}' is sealed (\"{SealedSectionKey}\": true)." );
                    success = false;
                }
            }
        }
        return success;

        // A section of a "Defaults": one of its ancestors is a "Defaults" (the "Defaults" itself is a bag, not a section).
        static bool IsInDefaults( string path )
        {
            var segments = path.Split( ':' );
            for( int i = 0; i < segments.Length - 1; ++i )
            {
                if( segments[i].Equals( ConfigurationSectionExtension.DefaultsKey, StringComparison.OrdinalIgnoreCase ) ) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Reads a raw value at <paramref name="path"/> below an anchor: the nearest layer that has it (see <see cref="GetSectionAndDefaults"/>).
    /// The section that holds it is accessed for the <paramref name="tracker"/>.
    /// </summary>
    /// <param name="anchor">The section the caller reads from.</param>
    /// <param name="path">The path below the anchor.</param>
    /// <param name="allowDefaults">True to look up the <c>"Defaults"</c> above the anchor.</param>
    /// <param name="tracker">The tracker of the accesses, if any.</param>
    /// <returns>
    /// The value (null when no layer has the path, or when the nearest one is a section) and the path where it has been found
    /// (null when no layer has it).
    /// </returns>
    public static (string? Value, string? Path) ReadKey( ImmutableConfigurationSection anchor,
                                                         string path,
                                                         bool allowDefaults,
                                                         ConfigurationAccessTracker? tracker = null )
    {
        foreach( var layer in GetSectionAndDefaults( anchor, path, allowDefaults ) )
        {
            if( layer == null ) continue;
            tracker?.Track( layer );
            return (layer.Value, layer.Path);
        }
        return (null, null);
    }

    // The collector of a reading: a problem that the reader can default is a warning when the reading is lenient.
    sealed class Reading
    {
        public Reading( UserMessageCollector collector, bool lenient, bool compileView, ConfigurationAccessTracker? tracker = null )
        {
            Collector = collector;
            Lenient = lenient;
            CompileView = compileView;
            Tracker = tracker;
        }

        public ConfigurationAccessTracker? Tracker { get; }

        // The section a value is taken from.
        public void Track( ImmutableConfigurationSection s ) => Tracker?.Track( s );

        public UserMessageCollector Collector { get; }

        public bool Lenient { get; }

        // Only the Compile values are read, the model is not validated.
        public bool CompileView { get; }

        public int ErrorCount => Collector.ErrorCount;

        public void Error( string message ) => Collector.Error( message );

        // An unknown key or an unreadable value: the key keeps its default when the reading is lenient.
        public void Problem( string message )
        {
            if( Lenient ) Collector.Warn( message + " Its default is used." );
            else Collector.Error( message );
        }
    }

    /// <summary>
    /// Gets the error of a configuration that writes a value of the build (<see cref="ConfigurationPropertyDescription.IsBuildOutput"/>).
    /// </summary>
    /// <param name="path">The path of the value.</param>
    /// <returns>The message.</returns>
    public static string BuildOutputMessage( string path ) => $"'{path}' is written by the build, never by the configuration: remove it.";

    // inCompile: the model is the content of a Compile property (its properties are Compile values).
    static object? ReadModel( ConfigurationModelDescription d,
                              IReadOnlyList<ImmutableConfigurationSection?> layers,
                              string path,
                              Reading collector,
                              bool inCompile,
                              HashSet<string>? reservedKeys = null,
                              ImmutableConfigurationSection? owner = null,
                              bool sealedChecked = false )
    {
        int errorCount = collector.ErrorCount;
        if( !sealedChecked ) CheckSealedSections( layers, collector.Collector, collector.Tracker );
        // Every level has been checked for its seal: the farther ones have nothing else to say.
        if( d.IsNearestDefaults ) layers = KeepNearest( layers );
        // The section of a model may be a scalar: true (the model with its defaults) or false (handled by the owner of the
        // section: no entry, the default of a nested model). Any other scalar is a problem. The nearest scalar is accessed.
        // An empty value is an empty section (the .NET configuration represents an empty object by an empty value).
        bool isNearest = true;
        foreach( var l in layers )
        {
            if( l == null ) continue;
            if( IsScalar( l ) )
            {
                if( !IsBooleanSection( l, out _ ) ) collector.Problem( ScalarSectionMessage( l ) );
                else if( isNearest ) collector.Track( l );
            }
            isNearest = false;
        }
        // An unknown key of the own section is a problem: a misspelled key is never silent. The keys of the layers above
        // (a "Defaults") are checked by the tracker of the accesses, once, at the end of the readings. "Defaults" is
        // reserved; the undescribed keys are the slots of a model that has slots.
        var slots = d.Slots;
        var entriesProperty = d.Entries;
        List<ImmutableConfigurationSection>? slotSections = slots != null ? new() : null;
        var own = layers.Count > 0 ? layers[0] : null;
        if( own != null )
        {
            foreach( var c in own.GetChildren() )
            {
                if( !IsUndescribed( d, c, reservedKeys ) || entriesProperty != null ) continue;
                if( slotSections != null ) slotSections.Add( c );
                else
                {
                    var keys = string.Join( ", ", d.Properties.Where( p => !p.IsBuildOutput ).Select( p => p.Name ) );
                    collector.Problem( $"Unknown key '{c.Path}': the keys of '{own.Path}' are {(keys.Length > 0 ? keys : "none")}." );
                }
            }
        }
        var values = new ConfigurationModelValues( d.Properties.Length );
        for( int i = 0; i < d.Properties.Length; i++ )
        {
            var p = d.Properties[i];
            if( p.Kind == ConfigurationPropertyKind.SectionKinds )
            {
                // The slots are the structure of the model: set in every view, the owner reads them.
                values.Set( i, new ConfigurationSlots( owner ?? own, slotSections! ) );
                continue;
            }
            if( p.Kind == ConfigurationPropertyKind.Entries )
            {
                // The entries are the structure of the model too: read in every view (an entry is entered for its own
                // Compile values in the Compile view).
                var entries = ReadEntries( d, p, layers, reservedKeys, collector, inCompile || p.Level == ConfigurationLevel.Compile, own );
                if( entries != null ) values.Set( i, p.CreateCollection!( entries ) );
                continue;
            }
            var sub = layers.Select( l => l?.TryGetSection( p.Name ) ).ToArray();
            // The build reads what the configuration writes: never a value that the build itself writes.
            if( collector.CompileView && p.IsBuildOutput )
            {
                foreach( var s in sub )
                {
                    if( s != null ) collector.Error( BuildOutputMessage( s.Path ) );
                }
                continue;
            }
            // A property read on the owner's own section only: a value in a level above is an error.
            if( p.IsNoDefaults && sub.Length > 1 )
            {
                bool above = false;
                for( int iL = 1; iL < sub.Length; ++iL )
                {
                    if( sub[iL] is { } s )
                    {
                        collector.Error( $"'{s.Path}' can't be set here: '{p.Name}' is read on its owner's own section only (\"Defaults\" can't set it)." );
                        above = true;
                    }
                }
                if( above ) continue;
                sub = [sub[0]];
            }
            // A nested model checks its levels (ReadModel); the other sections are checked here.
            if( p.Kind is ConfigurationPropertyKind.List or ConfigurationPropertyKind.Dictionary or ConfigurationPropertyKind.Opaque )
            {
                CheckSealedSections( sub, collector.Collector, collector.Tracker );
            }
            bool subSealedChecked = false;
            if( p.IsNearestDefaults )
            {
                if( p.Kind == ConfigurationPropertyKind.Model )
                {
                    CheckSealedSections( sub, collector.Collector, collector.Tracker );
                    subSealedChecked = true;
                }
                sub = KeepNearest( sub );
            }
            var nearest = Array.Find( sub, s => s != null );
            var propertyPath = nearest?.Path ?? $"{path}:{p.Name}";
            bool isCompile = inCompile || p.Level == ConfigurationLevel.Compile;
            // The Compile view: a value that is not Compile keeps its default; a nested model is entered for its own
            // Compile values.
            if( collector.CompileView && !isCompile )
            {
                if( p.Kind == ConfigurationPropertyKind.Model && nearest != null && (!IsScalar( nearest ) || IsTrueSection( nearest, collector )) )
                {
                    var nested = ReadModel( p.Model!, sub, propertyPath, collector, inCompile: false, sealedChecked: subSealedChecked );
                    if( nested != null ) values.Set( i, nested );
                }
                continue;
            }
            switch( p.Kind )
            {
                case ConfigurationPropertyKind.Value:
                    if( nearest == null ) break;
                    collector.Track( nearest );
                    if( TryReadValue( nearest, p.ValueType!, collector, out var v ) ) values.Set( i, v );
                    continue;
                case ConfigurationPropertyKind.Model:
                    // false: the default of the nested model; another scalar: a problem (its default).
                    if( nearest != null && IsScalar( nearest ) && !IsTrueSection( nearest, collector ) ) continue;
                    // The owner of the slots of a nested model is its own section, even missing (with its lookup
                    // parents): the anchor of the readings of its slots, that pull the "Defaults" above it. So a nested
                    // model that has slots is read without its section (a party without keys still has its features).
                    var nestedOwner = sub[0] ?? (own != null && p.Model!.Slots != null ? own.GetSection( p.Name ) : null);
                    if( nearest == null && (nestedOwner == null || p.Model!.Slots == null) ) break;
                    var m = ReadModel( p.Model!, sub, nearest?.Path ?? nestedOwner!.Path, collector, isCompile, owner: nestedOwner, sealedChecked: subSealedChecked );
                    if( m != null ) values.Set( i, m );
                    continue;
                case ConfigurationPropertyKind.List:
                    if( nearest == null ) break;
                    // A list is taken whole: its items are accessed.
                    collector.Track( nearest );
                    var items = ReadList( p, nearest, collector );
                    if( items != null ) values.Set( i, p.CreateCollection!( items ) );
                    continue;
                case ConfigurationPropertyKind.Dictionary:
                    if( nearest == null ) break;
                    var entries = ReadDictionary( p, sub, collector );
                    values.Set( i, p.CreateCollection!( entries ) );
                    continue;
                case ConfigurationPropertyKind.Opaque:
                    if( nearest == null ) break;
                    collector.Track( nearest );
                    values.Set( i, nearest );
                    continue;
            }
            // No layer has the key.
            if( p.IsRequired ) collector.Error( $"'{propertyPath}' is required." );
        }
        object model;
        try
        {
            model = d.Create( values );
        }
        catch( Exception ex )
        {
            // A setter that rejects its value: the setter of a [Run] property validates (the same code handles a change
            // while the application runs).
            var inner = ex is System.Reflection.TargetInvocationException { InnerException: { } i } ? i : ex;
            collector.Error( $"Invalid configuration of '{path}': {inner.Message}" );
            return null;
        }
        // Every model (the root, a nested one, an item of a list, an entry of a dictionary) is validated once its keys
        // (and its own models) are read without error. A Compile view is not: its other values are their defaults.
        if( !collector.CompileView && model is IConfigurationModel validated && collector.ErrorCount == errorCount )
        {
            validated.Validate( new ValidationContext( collector.Collector, path ) );
        }
        return model;
    }

    // The nearest layer only, at its place (the first one remains the own section, even missing).
    internal static ImmutableConfigurationSection?[] KeepNearest( IReadOnlyList<ImmutableConfigurationSection?> layers )
    {
        var result = new ImmutableConfigurationSection?[layers.Count];
        for( int i = 0; i < result.Length; ++i )
        {
            if( (result[i] = layers[i]) != null ) break;
        }
        return result;
    }

    // Whether a section is a scalar: a non empty value (an empty value is an empty section: the .NET configuration
    // represents an empty object by an empty value).
    static bool IsScalar( ImmutableConfigurationSection s ) => !string.IsNullOrEmpty( s.Value );

    // Whether a scalar section is true or false.
    static bool IsBooleanSection( ImmutableConfigurationSection s, out bool value )
    {
        value = false;
        return s.Value != null && bool.TryParse( s.Value, out value );
    }

    static string ScalarSectionMessage( ImmutableConfigurationSection s ) => $"'{s.Path}' must be a section, true or false.";

    // The nearest section of an entry or of a nested model is a scalar: true reads the model (with its defaults), false is
    // accessed (no entry, the default), another scalar is a problem.
    static bool IsTrueSection( ImmutableConfigurationSection s, Reading collector )
    {
        if( !IsBooleanSection( s, out var value ) )
        {
            collector.Problem( ScalarSectionMessage( s ) );
            return false;
        }
        if( !value ) collector.Track( s );
        return value;
    }

    // A key of a model's section that the model doesn't describe: not one of its properties, not reserved (the options of
    // its owner), not "Defaults", not "SealedSection". It is a slot or an entry when the model has them, an unknown key
    // otherwise.
    static bool IsUndescribed( ConfigurationModelDescription d, ImmutableConfigurationSection c, HashSet<string>? reservedKeys )
    {
        return d.Find( c.Key ) == null
               && reservedKeys?.Contains( c.Key ) != true
               && !IsReservedKey( c.Key );
    }

    /// <summary>
    /// Gets whether a key is reserved at any level of a configuration: <see cref="ConfigurationSectionExtension.DefaultsKey"/>
    /// or <see cref="SealedSectionKey"/> (never a model key, a slot or an entry).
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns>True for a reserved key.</returns>
    public static bool IsReservedKey( string key )
    {
        return key.Equals( ConfigurationSectionExtension.DefaultsKey, StringComparison.OrdinalIgnoreCase )
               || key.Equals( SealedSectionKey, StringComparison.OrdinalIgnoreCase );
    }

    // The entries of a model: the undescribed keys of its layers (the union, in the order of their first appearance, the
    // nearest layer first), each one read as an entry model from its layers, key by key (as a dictionary of models). An
    // entries property read on the own section only: an entry in a layer above is an error. Returns null on such an error.
    static List<KeyValuePair<string, object?>>? ReadEntries( ConfigurationModelDescription d,
                                                             ConfigurationPropertyDescription p,
                                                             IReadOnlyList<ImmutableConfigurationSection?> layers,
                                                             HashSet<string>? reservedKeys,
                                                             Reading collector,
                                                             bool inCompile,
                                                             ImmutableConfigurationSection? own )
    {
        var names = new List<string>();
        bool above = false;
        for( int iL = 0; iL < layers.Count; ++iL )
        {
            if( layers[iL] is not { } l ) continue;
            foreach( var c in l.GetChildren() )
            {
                if( !IsUndescribed( d, c, reservedKeys ) ) continue;
                if( iL > 0 && p.IsNoDefaults )
                {
                    collector.Error( $"'{c.Path}' can't be set here: '{p.Name}' is read on its owner's own section only (\"Defaults\" can't set it)." );
                    above = true;
                    continue;
                }
                if( !names.Contains( c.Key, StringComparer.OrdinalIgnoreCase ) ) names.Add( c.Key );
            }
        }
        if( above ) return null;
        var result = new List<KeyValuePair<string, object?>>( names.Count );
        foreach( var name in names )
        {
            var entryLayers = layers.Select( l => l?.TryGetSection( name ) ).ToArray();
            var nearest = Array.Find( entryLayers, s => s != null )!;
            // false: no entry (it removes an entry of a farther level); another scalar: a problem (no entry).
            if( IsScalar( nearest ) && !IsTrueSection( nearest, collector ) ) continue;
            if( p.IsNearestDefaults )
            {
                CheckSealedSections( entryLayers, collector.Collector, collector.Tracker );
                entryLayers = KeepNearest( entryLayers );
            }
            // The owner of the slots of an entry is its own section, even missing (with its lookup parents).
            var entryOwner = entryLayers[0] ?? own?.GetSection( name ) ?? nearest;
            var m = ReadModel( p.Model!, entryLayers, entryOwner.Path, collector, inCompile, owner: entryOwner, sealedChecked: p.IsNearestDefaults );
            result.Add( new KeyValuePair<string, object?>( name, m ) );
        }
        return result;
    }

    static List<object?>? ReadList( ConfigurationPropertyDescription p, ImmutableConfigurationSection section, Reading collector )
    {
        var result = new List<object?>();
        bool success = true;
        if( section.Value != null )
        {
            // A list of values may be a comma separated string.
            if( p.Model != null )
            {
                collector.Error( $"'{section.Path}' must be a list of sections." );
                return null;
            }
            // A list of type names is never split: a type name has a comma ("*, Acme"), the string is one entry.
            var texts = p.IsTypeNames
                            ? (section.Value.Trim() is { Length: > 0 } one ? [one] : Array.Empty<string>())
                            : section.Value.Split( ',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries );
            foreach( var s in texts )
            {
                if( TryConvert( s, p.ValueType!, out var v ) ) result.Add( v );
                else
                {
                    collector.Problem( $"'{section.Path}' contains '{s}': {DisplayName( p.ValueType! )} expected." );
                    success = false;
                }
            }
            return success ? result : null;
        }
        foreach( var item in section.GetChildren().OrderBy( c => int.TryParse( c.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var n ) ? n : int.MaxValue ) )
        {
            if( p.Model != null )
            {
                // In the Compile view, a list is read only when it is a Compile value: its items are.
                var m = ReadModel( p.Model, [item], item.Path, collector, inCompile: true );
                if( m == null ) success = false;
                result.Add( m );
            }
            else if( item.Value != null && TryConvert( item.Value, p.ValueType!, out var v ) )
            {
                result.Add( v );
            }
            else
            {
                collector.Problem( $"'{item.Path}' = '{item.Value}': {DisplayName( p.ValueType! )} expected." );
                success = false;
            }
        }
        return success ? result : null;
    }

    static List<KeyValuePair<string, object?>> ReadDictionary( ConfigurationPropertyDescription p,
                                                               ImmutableConfigurationSection?[] layers,
                                                               Reading collector )
    {
        // The union of the entries of the layers, in the order of their first appearance (the nearest layer first). In a
        // dictionary of models, "Defaults" is reserved: it holds the defaults of the entries (pulled by the readers anchored
        // on an entry), it is not an entry. "SealedSection" is reserved in every dictionary: it seals the dictionary.
        var names = new List<string>();
        foreach( var l in layers )
        {
            if( l == null ) continue;
            foreach( var c in l.GetChildren() )
            {
                if( c.Key.Equals( SealedSectionKey, StringComparison.OrdinalIgnoreCase ) ) continue;
                if( p.Model != null && c.Key.Equals( ConfigurationSectionExtension.DefaultsKey, StringComparison.OrdinalIgnoreCase ) ) continue;
                if( !names.Contains( c.Key, StringComparer.OrdinalIgnoreCase ) ) names.Add( c.Key );
            }
        }
        var result = new List<KeyValuePair<string, object?>>( names.Count );
        foreach( var name in names )
        {
            var entryLayers = layers.Select( l => l?.TryGetSection( name ) ).ToArray();
            var nearest = Array.Find( entryLayers, s => s != null )!;
            if( p.Model != null )
            {
                // false: no entry; another scalar: a problem (no entry).
                if( IsScalar( nearest ) && !IsTrueSection( nearest, collector ) ) continue;
                // In the Compile view, a dictionary is read only when it is a Compile value: its entries are.
                var m = ReadModel( p.Model, entryLayers, nearest.Path, collector, inCompile: true );
                result.Add( new KeyValuePair<string, object?>( name, m ) );
            }
            // A value: the one of the nearest layer.
            else
            {
                collector.Track( nearest );
                if( TryReadValue( nearest, p.ValueType!, collector, out var v ) )
                {
                    result.Add( new KeyValuePair<string, object?>( name, v ) );
                }
            }
        }
        return result;
    }

    // A value, or the handle of a secret for a ConfigurationSecretValue (read before the handles are resolved).
    static bool TryReadValue( ImmutableConfigurationSection s, Type type, Reading collector, out object? value )
    {
        value = null;
        if( s.Value == null )
        {
            if( type == typeof( ConfigurationSecretValue ) )
            {
                // The handle (or the optional one), and its optional development default (its value stays in the
                // configuration: the model only knows that there is one).
                var children = s.GetChildren().ToList();
                var handles = children.Where( c => c.Key.Equals( ConfigurationSecret.HandleKey, StringComparison.OrdinalIgnoreCase )
                                                   || c.Key.Equals( ConfigurationSecret.OptionalHandleKey, StringComparison.OrdinalIgnoreCase ) ).ToList();
                var d = children.FirstOrDefault( c => ConfigurationSecret.IsDevDefaultKey( c.Key ) );
                if( handles.Count == 1 && handles[0] is var h && ConfigurationSecret.IsValidName( h.Value )
                    && children.Count == (d == null ? 1 : 2)
                    && (d == null || d.Value != null) )
                {
                    bool isOptional = h.Key.Equals( ConfigurationSecret.OptionalHandleKey, StringComparison.OrdinalIgnoreCase );
                    value = ConfigurationSecretValue.FromHandle( h.Value, isOptional, hasDevDefault: d != null );
                    return true;
                }
            }
            collector.Problem( $"'{s.Path}' must be a value ({DisplayName( type )}), not a section." );
            return false;
        }
        if( TryConvert( s.Value, type, out value ) ) return true;
        collector.Problem( $"'{s.Path}' = '{s.Value}': {DisplayName( type )} expected." );
        return false;
    }

    /// <summary>
    /// Converts a configuration text to a value of a basic type (the invariant culture).
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="type">The value type (not a nullable).</param>
    /// <param name="value">The value.</param>
    /// <returns>True on success, false when the text is not a value of the type.</returns>
    public static bool TryConvert( string text, Type type, out object? value )
    {
        var inv = CultureInfo.InvariantCulture;
        value = null;
        if( type == typeof( string ) ) { value = text; return true; }
        if( type == typeof( ConfigurationSecretValue ) ) { value = ConfigurationSecretValue.FromValue( text ); return true; }
        if( type == typeof( bool ) ) { if( bool.TryParse( text, out var b ) ) value = b; }
        else if( type == typeof( int ) ) { if( int.TryParse( text, NumberStyles.Integer, inv, out var i ) ) value = i; }
        else if( type == typeof( long ) ) { if( long.TryParse( text, NumberStyles.Integer, inv, out var l ) ) value = l; }
        else if( type == typeof( double ) ) { if( double.TryParse( text, NumberStyles.Float, inv, out var f ) ) value = f; }
        else if( type == typeof( decimal ) ) { if( decimal.TryParse( text, NumberStyles.Number, inv, out var m ) ) value = m; }
        else if( type == typeof( TimeSpan ) ) { if( TimeSpan.TryParse( text, inv, out var t ) ) value = t; }
        else if( type == typeof( Guid ) ) { if( Guid.TryParse( text, out var g ) ) value = g; }
        else if( type == typeof( Uri ) ) { if( Uri.TryCreate( text, UriKind.RelativeOrAbsolute, out var u ) ) value = u; }
        else if( type.IsEnum )
        {
            // By name only: a number is not a name.
            if( !int.TryParse( text, out _ ) && Enum.TryParse( type, text, ignoreCase: true, out var e ) ) value = e;
        }
        else
        {
            Throw.NotSupportedException( $"Unsupported configuration value type '{type}'." );
        }
        return value != null;
    }

    // The context of IConfigurationModel.Validate: the messages go to the collector of the reading.
    sealed class ValidationContext : IConfigurationValidationContext
    {
        readonly UserMessageCollector _collector;

        public ValidationContext( UserMessageCollector collector, string path )
        {
            _collector = collector;
            Path = path;
        }

        public string Path { get; }

        public void Error( string message ) => _collector.Error( message );

        public void Warn( string message ) => _collector.Warn( message );
    }

    static string DisplayName( Type t ) => t.IsEnum
                                            ? $"one of {string.Join( ", ", Enum.GetNames( t ) )}"
                                            : t == typeof( TimeSpan )
                                                ? "a time span (\"00:05:00\", \"1.00:00:00\")"
                                                : t == typeof( ConfigurationSecretValue )
                                                    ? $"a value or a secret handle {{ \"{ConfigurationSecret.HandleKey}\": \"<Name>\" }} or {{ \"{ConfigurationSecret.OptionalHandleKey}\": \"<Name>\" }} (with an optional \"{ConfigurationSecret.DevDefaultKey}\")"
                                                    : $"a {t.Name}";
}
