using CK.Core;
using NUnit.Framework;
using Shouldly;
using System.Linq;
using static CK.Testing.MonitorTestHelper;

namespace CK.ConfigurationReader.Tests;

[TestFixture]
public class SealedSectionTests
{
    static UserMessageCollector Collector() => new UserMessageCollector( new CurrentCultureInfo( new TranslationService(), NormalizedCultureInfo.CodeDefault ) );

    static string[] Errors( UserMessageCollector c ) => c.UserMessages.Where( m => m.Level == UserMessageLevel.Error ).Select( m => m.Text ).ToArray();

    static ImmutableConfigurationSection Root( string json ) => ImmutableConfigurationSection.CreateFromJson( "AppIdentity", json );

    [Test]
    public void a_sealed_section_cant_be_redefined_by_a_nearer_level()
    {
        var root = Root( """
            {
              "Defaults": { "HttpEndpoint": { "Port": 1, "SealedSection": true } },
              "Tenants": {
                "Acme": {
                  "Defaults": { "HttpEndpoint": { "Port": 2 } },
                  "Local": { "HttpEndpoint": { "Thing": true } }
                }
              },
              "Local": {}
            }
            """ );
        var c = Collector();
        // The own section and the nearer "Defaults" both redefine it.
        ConfigurationModelReader.TryRead<EndpointModel>( root.GetRequiredSection( "Tenants:Acme:Local" ), "HttpEndpoint", c, allowDefaults: true, out var m ).ShouldBeFalse();
        Errors( c ).ShouldBe( ["'AppIdentity:Tenants:Acme:Local:HttpEndpoint' can't be set here: 'AppIdentity:Defaults:HttpEndpoint' is sealed (\"SealedSection\": true).",
                               "'AppIdentity:Tenants:Acme:Defaults:HttpEndpoint' can't be set here: 'AppIdentity:Defaults:HttpEndpoint' is sealed (\"SealedSection\": true)."] );

        // Without a nearer level, the sealed section is read as usual ("SealedSection" is no unknown key).
        c = Collector();
        ConfigurationModelReader.TryRead<EndpointModel>( root.GetSection( "Local" ), "HttpEndpoint", c, allowDefaults: true, out m ).ShouldBeTrue();
        m.ShouldNotBeNull().Port.ShouldBe( 1 );
        Errors( c ).ShouldBeEmpty();
    }

    [Test]
    public void a_value_counts_as_a_redefinition()
    {
        var root = Root( """
            {
              "Defaults": { "HttpEndpoint": { "Port": 1, "SealedSection": true } },
              "Local": { "HttpEndpoint": false }
            }
            """ );
        var c = Collector();
        ConfigurationModelReader.GetSectionAndDefaults( root.GetSection( "Local" ), "HttpEndpoint", allowDefaults: true, c );
        Errors( c ).ShouldBe( ["'AppIdentity:Local:HttpEndpoint' can't be set here: 'AppIdentity:Defaults:HttpEndpoint' is sealed (\"SealedSection\": true)."] );
    }

    [Test]
    public void a_seal_covers_the_paths_below_it()
    {
        var root = Root( """
            {
              "Defaults": { "HttpEndpoint": { "SealedSection": true, "Passkey": { "RpId": "a.com" } } },
              "Local": { "HttpEndpoint": { "Passkey": { "RpId": "b.com" } } }
            }
            """ );
        // A hand reader of a path below the sealed section.
        var c = Collector();
        ConfigurationModelReader.GetSectionAndDefaults( root.GetSection( "Local" ), "HttpEndpoint:Passkey", allowDefaults: true, c );
        Errors( c ).ShouldBe( ["'AppIdentity:Local:HttpEndpoint' can't be set here: 'AppIdentity:Defaults:HttpEndpoint' is sealed (\"SealedSection\": true)."] );
        // Without a collector, nothing is checked.
        ConfigurationModelReader.GetSectionAndDefaults( root.GetSection( "Local" ), "HttpEndpoint:Passkey", allowDefaults: true ).Count.ShouldBe( 2 );
    }

    [Test]
    public void a_nested_model_and_a_dictionary_can_be_sealed()
    {
        var root = Root( """
            {
              "Defaults": {
                "Mixer": {
                  "Assemblies": { "Default": "A", "Aliases": { "Acme.Plugins": "P" }, "SealedSection": true },
                  "Names": { "X": "x", "SealedSection": true }
                }
              },
              "Local": { "Mixer": { "Assemblies": { "Aliases": { "Other": "O" } }, "Names": { "Y": "y" } } },
              "Other": { "Mixer": {} }
            }
            """ );
        var c = Collector();
        ConfigurationModelReader.TryRead<MixerModel>( root.GetSection( "Local" ), "Mixer", c, allowDefaults: true, out _ ).ShouldBeFalse();
        Errors( c ).ShouldBe( ["'AppIdentity:Local:Mixer:Assemblies' can't be set here: 'AppIdentity:Defaults:Mixer:Assemblies' is sealed (\"SealedSection\": true).",
                               "'AppIdentity:Local:Mixer:Names' can't be set here: 'AppIdentity:Defaults:Mixer:Names' is sealed (\"SealedSection\": true)."],
                              ignoreOrder: true );

        // Not redefined: the sealed sections are read, "SealedSection" is no dictionary entry.
        c = Collector();
        ConfigurationModelReader.TryRead<MixerModel>( root.GetSection( "Other" ), "Mixer", c, allowDefaults: true, out var m ).ShouldBeTrue();
        Errors( c ).ShouldBeEmpty();
        m.ShouldNotBeNull().Assemblies.ShouldNotBeNull().Default.ShouldBe( "A" );
        m.Assemblies.Aliases.ShouldBe( new[] { new System.Collections.Generic.KeyValuePair<string, string>( "Acme.Plugins", "P" ) } );
        m.Names.Keys.ShouldBe( ["X"] );
    }

    [Test]
    public void the_farther_levels_still_combine_and_false_seals_nothing()
    {
        var root = Root( """
            {
              "Defaults": { "HttpEndpoint": { "Port": 1, "Thing": true } },
              "Tenants": {
                "Acme": {
                  "Defaults": { "HttpEndpoint": { "Port": 2, "SealedSection": true } },
                  "Local": {}
                },
                "Beta": {
                  "Defaults": { "HttpEndpoint": { "Port": 3, "SealedSection": false } },
                  "Local": { "HttpEndpoint": { "Port": 4 } }
                },
                "Bad": {
                  "Defaults": { "HttpEndpoint": { "SealedSection": "yes" } },
                  "Local": {}
                }
              }
            }
            """ );
        var c = Collector();
        ConfigurationModelReader.TryRead<EndpointModel>( root.GetRequiredSection( "Tenants:Acme:Local" ), "HttpEndpoint", c, allowDefaults: true, out var m ).ShouldBeTrue();
        m.ShouldNotBeNull().Port.ShouldBe( 2 );
        m.Thing.ShouldBeTrue();
        ConfigurationModelReader.TryRead<EndpointModel>( root.GetRequiredSection( "Tenants:Beta:Local" ), "HttpEndpoint", c, allowDefaults: true, out m ).ShouldBeTrue();
        m.ShouldNotBeNull().Port.ShouldBe( 4 );
        Errors( c ).ShouldBeEmpty();
        ConfigurationModelReader.TryRead<EndpointModel>( root.GetRequiredSection( "Tenants:Bad:Local" ), "HttpEndpoint", c, allowDefaults: true, out _ ).ShouldBeFalse();
        Errors( c ).ShouldBe( ["'AppIdentity:Tenants:Bad:Defaults:HttpEndpoint:SealedSection' must be true or false."] );
    }

    [Test]
    public void SealedSection_is_a_reserved_key()
    {
        ConfigurationModelDescription.TryGet( typeof( SealedSectionKeyModel ), out _, out var error ).ShouldBeFalse();
        error.ShouldContain( "\"SealedSection\" is a reserved key" );
        ConfigurationModelReader.IsReservedKey( "sealedsection" ).ShouldBeTrue();
        ConfigurationModelReader.IsReservedKey( "Defaults" ).ShouldBeTrue();

        // Never a slot (a sealed section is in a "Defaults": read here as a section of its own).
        var root = Root( """{ "Defaults": { "Local": { "SealedSection": true, "HttpEndpoint": true } } }""" );
        var c = Collector();
        ConfigurationModelReader.TryRead<PartyModel>( root.GetRequiredSection( "Defaults" ), "Local", c, allowDefaults: false, out var party ).ShouldBeTrue();
        party.ShouldNotBeNull().Features.Keys.ShouldBe( ["HttpEndpoint"] );

        // The JSON Schema accepts it in every object.
        var schema = ConfigurationModelSchema.ToJsonSchema( ConfigurationModelDescription.Get( typeof( MixerModel ) ) );
        TestHelper.Monitor.Info( schema.ToJsonString() );
        schema["properties"]!["SealedSection"]!["type"]!.GetValue<string>().ShouldBe( "boolean" );
        schema["properties"]!["Names"]!["properties"]!["SealedSection"].ShouldNotBeNull();
    }

    [Test]
    public void a_SealedSection_outside_a_Defaults_seals_nothing_and_is_an_error()
    {
        // Nothing is nearer than the own section of the reader: only a section of a "Defaults" can be sealed.
        foreach( var value in new[] { "true", "false" } )
        {
            var root = Root( $$"""{ "Local": { "HttpEndpoint": { "Port": 2, "SealedSection": {{value}} } } }""" );
            var c = Collector();
            ConfigurationModelReader.TryRead<EndpointModel>( root.GetSection( "Local" ), "HttpEndpoint", c, allowDefaults: true, out _ ).ShouldBeFalse();
            Errors( c ).ShouldBe( ["'AppIdentity:Local:HttpEndpoint:SealedSection' seals nothing: only a section of a \"Defaults\" can be sealed (a nearer level can't redefine it)."] );
        }
        // A nested section of the own section neither.
        var nested = Root( """{ "Local": { "Mixer": { "Names": { "X": "x", "SealedSection": true } } } }""" );
        var collector = Collector();
        ConfigurationModelReader.TryRead<MixerModel>( nested.GetSection( "Local" ), "Mixer", collector, allowDefaults: true, out _ ).ShouldBeFalse();
        Errors( collector ).ShouldBe( ["'AppIdentity:Local:Mixer:Names:SealedSection' seals nothing: only a section of a \"Defaults\" can be sealed (a nearer level can't redefine it)."] );
    }

    [Test]
    public void a_SealedSection_is_never_an_unaccessed_default()
    {
        var root = Root( """
            {
              "Defaults": { "HttpEndpoint": { "Port": 1, "SealedSection": true }, "Unread": { "SealedSection": true } },
              "Local": {}
            }
            """ );
        var tracker = new ConfigurationAccessTracker();
        var c = Collector();
        ConfigurationModelReader.TryRead<EndpointModel>( root.GetSection( "Local" ), "HttpEndpoint", c, allowDefaults: true, out _, tracker ).ShouldBeTrue();
        tracker.GetUnaccessedDefaults( root ).ShouldBeEmpty();
    }
}
