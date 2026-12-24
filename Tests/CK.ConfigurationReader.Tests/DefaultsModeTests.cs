using CK.CodeGen;
using CK.Core;
using CK.Setup;
using NUnit.Framework;
using Shouldly;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using static CK.Testing.MonitorTestHelper;

namespace CK.ConfigurationReader.Tests;

/// <summary>
/// A set and its exclusions (the shape of a Cris frontier): taken whole from the nearest level.
/// </summary>
[ConfigurationModel( Defaults = DefaultsMode.Nearest )]
public class SetModel : IConfigurationModel
{
    [ConfigurationTypeNames]
    public IReadOnlyList<string> Types { get; init; } = [];

    [ConfigurationTypeNames]
    public IReadOnlyList<string> Excluded { get; init; } = [];
}

/// <summary>
/// The mode is inherited.
/// </summary>
public sealed class SpecializedSetModel : SetModel
{
}

/// <summary>
/// An empty attribute: the default options.
/// </summary>
[ConfigurationModel]
public sealed class PairModel : IConfigurationModel
{
    public string? A { get; init; }

    public string? B { get; init; }
}

[ConfigurationModel]
public sealed class ChannelModel : IConfigurationModel
{
    public SetModel? Frontier { get; init; }

    public IReadOnlyDictionary<string, SetModel> Named { get; init; } = new Dictionary<string, SetModel>();

    public PairModel? Merged { get; init; }

    [ConfigurationDefaults( DefaultsMode.Nearest )]
    public PairModel? Whole { get; init; }

    [ConfigurationDefaults( DefaultsMode.Nearest )]
    public IReadOnlyDictionary<string, string>? Map { get; init; }

    [ConfigurationDefaults( DefaultsMode.None )]
    public PairModel? Own { get; init; }
}

[TestFixture]
public class DefaultsModeTests
{
    const string _defaults = """
        { "C": { "Frontier": { "Types": [ "D" ], "Excluded": [ "DX" ] },
                 "Named": { "N": { "Types": [ "D" ], "Excluded": [ "DX" ] }, "O": { "Types": [ "O" ] } },
                 "Merged": { "A": "dA", "B": "dB" }, "Whole": { "A": "dA", "B": "dB" }, "Map": { "x": "1", "y": "2" } } }
        """;

    static UserMessageCollector Collector() => new UserMessageCollector( new CurrentCultureInfo( new TranslationService(), NormalizedCultureInfo.CodeDefault ) );

    static string[] Errors( UserMessageCollector c ) => c.UserMessages.Where( m => m.Level == UserMessageLevel.Error ).Select( m => m.Text ).ToArray();

    static ImmutableConfigurationSection Local( string local, string defaults = _defaults )
        => ImmutableConfigurationSection.CreateFromJson( "Root", $$"""{ "Defaults": {{defaults}}, "Local": {{local}} }""" ).GetSection( "Local" );

    static ChannelModel Read( string local, ConfigurationModelDescription? d = null )
    {
        var c = Collector();
        var m = ConfigurationModelReader.TryRead( d ?? ConfigurationModelDescription.Get( typeof( ChannelModel ) ), Local( local ), "C", c, allowDefaults: true );
        Errors( c ).ShouldBeEmpty();
        // The effective section is always what the model reads.
        var layers = ConfigurationModelReader.GetSectionAndDefaults( Local( local ), "C", allowDefaults: true );
        var effective = ConfigurationEffectiveSection.Get( ConfigurationModelDescription.Get( typeof( ChannelModel ) ), layers, "Root:Local:C" );
        ConfigurationModelReader.TryRead<ChannelModel>( effective, "Root:Local:C", c, out var fromEffective ).ShouldBeTrue();
        System.Text.Json.JsonSerializer.Serialize( fromEffective ).ShouldBe( System.Text.Json.JsonSerializer.Serialize( (ChannelModel?)m ) );
        return ((ChannelModel?)m).ShouldNotBeNull();
    }

    static void CheckModes( ConfigurationModelDescription? d )
    {
        // Not written: the "Defaults" give everything.
        var m = Read( "{}", d );
        m.Frontier.ShouldNotBeNull().Excluded.ShouldBe( ["DX"] );
        m.Whole.ShouldNotBeNull().B.ShouldBe( "dB" );
        m.Map.ShouldNotBeNull().Count.ShouldBe( 2 );

        m = Read( """
            { "C": { "Frontier": { "Types": [ "L" ] }, "Named": { "N": { "Types": [ "L" ] } },
                     "Merged": { "A": "lA" }, "Whole": { "A": "lA" }, "Map": { "x": "3" }, "Own": { "A": "o" } } }
            """, d );
        // The farther level doesn't complete a Nearest model (nested, or an entry: the entries are still merged)...
        m.Frontier.ShouldNotBeNull().Types.ShouldBe( ["L"] );
        m.Frontier.Excluded.ShouldBeEmpty();
        m.Named.Keys.ShouldBe( ["N", "O"], ignoreOrder: true );
        m.Named["N"].Excluded.ShouldBeEmpty();
        // ...nor a Nearest property, but it completes the others.
        m.Merged.ShouldNotBeNull().B.ShouldBe( "dB" );
        m.Whole.ShouldNotBeNull().B.ShouldBeNull();
        m.Map.ShouldNotBeNull().Keys.ShouldBe( ["x"] );
        m.Own.ShouldNotBeNull().A.ShouldBe( "o" );

        // true is the section with its own defaults: it is the nearest level.
        Read( """{ "C": { "Whole": true } }""", d ).Whole.ShouldNotBeNull().A.ShouldBeNull();
        Read( """{ "C": { "Merged": true } }""", d ).Merged.ShouldNotBeNull().A.ShouldBe( "dA" );
    }

    [Test]
    public void the_nearest_level_gives_a_Nearest_model_or_property_whole() => CheckModes( null );

    [Test]
    public void a_None_property_in_a_Defaults_is_an_error()
    {
        var c = Collector();
        ConfigurationModelReader.TryRead<ChannelModel>( Local( "{}", """{ "C": { "Own": { "A": "d" } } }""" ), "C", c, allowDefaults: true, out _ ).ShouldBeFalse();
        Errors( c ).ShouldHaveSingleItem().ShouldStartWith( "'Root:Defaults:C:Own' can't be set here" );
    }

    [Test]
    public void a_sealed_Nearest_section_can_not_be_redefined()
    {
        foreach( var (name, value) in new[] { ("Frontier", """{ "Types": [ "L" ] }"""), ("Whole", """{ "A": "l" }"""), ("Map", """{ "x": "l" }""") } )
        {
            var c = Collector();
            ConfigurationModelReader.TryRead<ChannelModel>( Local( $$"""{ "C": { "{{name}}": {{value}} } }""", $$"""{ "C": { "{{name}}": { "SealedSection": true } } }""" ),
                                                            "C", c, allowDefaults: true, out _ ).ShouldBeFalse();
            Errors( c ).ShouldHaveSingleItem().ShouldContain( $"'Root:Defaults:C:{name}' is sealed" );
        }
    }

    [Test]
    public void the_farther_levels_of_a_Nearest_model_are_not_read()
    {
        var tracker = new ConfigurationAccessTracker();
        var root = ImmutableConfigurationSection.CreateFromJson( "Root", """
            { "Defaults": { "C": { "Frontier": { "Types": [ "D" ], "Excluded": [ "DX" ] } } }, "Local": { "C": { "Frontier": { "Types": [ "L" ] } } } }
            """ );
        ConfigurationModelReader.TryRead<ChannelModel>( root.GetSection( "Local" ), "C", Collector(), allowDefaults: true, out _, tracker ).ShouldBeTrue();
        tracker.GetUnaccessedDefaults( root ).ShouldContain( p => p.StartsWith( "Root:Defaults:C:Frontier:Excluded" ) );
    }

    [Test]
    public void the_mode_is_in_the_description_and_in_the_schema()
    {
        ConfigurationModelDescription.Get( typeof( SetModel ) ).IsNearestDefaults.ShouldBeTrue();
        ConfigurationModelDescription.Get( typeof( SpecializedSetModel ) ).IsNearestDefaults.ShouldBeTrue();
        ConfigurationModelDescription.Get( typeof( PairModel ) ).IsNearestDefaults.ShouldBeFalse();
        ConfigurationModelDescription.Get( typeof( PairModel ) ).Properties.ShouldAllBe( p => !p.IsNoDefaults && !p.IsNearestDefaults );

        var schema = ConfigurationModelSchema.ToJsonSchema( ConfigurationModelDescription.Get( typeof( ChannelModel ) ) );
        schema["$defs"]![typeof( SetModel ).FullName!]!["x-ck-nearestDefaults"]!.GetValue<bool>().ShouldBeTrue();
        schema["$defs"]![typeof( PairModel ).FullName!]!["x-ck-nearestDefaults"].ShouldBeNull();
        schema["properties"]!["Whole"]!["x-ck-nearestDefaults"]!.GetValue<bool>().ShouldBeTrue();
        schema["properties"]!["Own"]!["x-ck-noDefaults"]!.GetValue<bool>().ShouldBeTrue();
        schema["x-ck-nearestDefaults"].ShouldBeNull();
    }

    [ConfigurationModel]
    public sealed class NotAModel
    {
        public string? A { get; init; }
    }

    [ConfigurationModel( Defaults = DefaultsMode.Nearest )]
    public sealed class NearestWithModeModel : IConfigurationModel
    {
        [ConfigurationDefaults( DefaultsMode.MergeKeyByKey )]
        public string? A { get; init; }
    }

    [ConfigurationModel]
    public sealed class SlotsWithModeModel : IConfigurationModel
    {
        [ConfigurationSectionKinds( "Party" ), ConfigurationDefaults( DefaultsMode.None )]
        public ConfigurationSlots Features { get; init; } = ConfigurationSlots.Empty;
    }

    [Test]
    public void the_misplaced_attributes_are_errors()
    {
        ConfigurationModelDescription.TryGet( typeof( NotAModel ), out _, out var error ).ShouldBeFalse();
        error.ShouldNotBeNull().ShouldContain( "doesn't implement IConfigurationModel" );
        ConfigurationModelDescription.TryGet( typeof( NearestWithModeModel ), out _, out error ).ShouldBeFalse();
        error.ShouldNotBeNull().ShouldContain( "is taken whole" );
        ConfigurationModelDescription.TryGet( typeof( SlotsWithModeModel ), out _, out error ).ShouldBeFalse();
        error.ShouldNotBeNull().ShouldContain( "each slot has its own" );
    }

    [Test]
    public void the_generated_description_has_the_modes()
    {
        var workspace = CodeWorkspace.Create();
        workspace.EnsureAssemblyReference( typeof( ChannelModel ) );
        workspace.EnsureAssemblyReference( typeof( ConfigurationModelDescription ) );
        workspace.EnsureAssemblyReference( typeof( System.Collections.Immutable.ImmutableArray ) );
        var host = workspace.Global.FindOrCreateNamespace( "CK._g" ).CreateType( "public static class Host" );
        new ConfigurationModelCodeWriter( host ).TryGetDescription( TestHelper.Monitor, typeof( ChannelModel ), out var channel ).ShouldBeTrue();
        host.Append( "public static global::CK.Core.ConfigurationModelDescription Channel => " ).Append( channel! ).Append( ";" ).NewLine();
        var path = Path.Combine( TestHelper.TestProjectFolder, "bin", "Generated", $"DefaultsMode{Guid.NewGuid():N}.dll" );
        Directory.CreateDirectory( Path.GetDirectoryName( path )! );
        var r = new CK.CodeGen.CodeGenerator( CodeWorkspace.Factory ).Generate( workspace, path, skipCompilation: false, loader: Assembly.LoadFrom );
        r.LogResult( TestHelper.Monitor );
        r.Success.ShouldBeTrue();
        var d = (ConfigurationModelDescription)r.Assembly!.GetType( "CK._g.Host" ).ShouldNotBeNull().GetProperty( "Channel" )!.GetValue( null )!;
        d.Find( "Own" ).ShouldNotBeNull().IsNoDefaults.ShouldBeTrue();
        CheckModes( d );
    }
}
