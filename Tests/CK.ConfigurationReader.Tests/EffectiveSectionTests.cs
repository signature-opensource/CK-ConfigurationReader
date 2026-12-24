using CK.Core;
using NUnit.Framework;
using Shouldly;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CK.ConfigurationReader.Tests;

[TestFixture]
public class EffectiveSectionTests
{
    public sealed class Nested : IConfigurationModel
    {
        public string? A { get; init; }
        public string? B { get; init; }
    }

    public sealed class Sample : IConfigurationModel
    {
        public IReadOnlyList<string> Urls { get; init; } = [];
        public int Port { get; init; } = 80;
        public ConfigurationSecretValue? Password { get; init; }
        public Nested? Nested { get; init; }
        public IReadOnlyDictionary<string, Nested> Named { get; init; } = new Dictionary<string, Nested>();
        [ConfigurationDefaults( DefaultsMode.None )]
        public string? Address { get; init; }
    }

    static ImmutableConfigurationSection? Effective( string local, string defaults )
    {
        var root = ImmutableConfigurationSection.CreateFromJson( "AppIdentity", $$"""{ "Defaults": {{defaults}}, "Local": {{local}} }""" );
        var layers = ConfigurationModelReader.GetSectionAndDefaults( root.GetSection( "Local" ), "F", allowDefaults: true );
        return ConfigurationEffectiveSection.Get( ConfigurationModelDescription.Get( typeof( Sample ) ), layers, "AppIdentity:Local:F" );
    }

    // The leaves, relative to the section.
    static string[] Leaves( ImmutableConfigurationSection? s )
    {
        var result = new List<string>();
        Collect( s.ShouldNotBeNull() );
        return result.ToArray();

        void Collect( ImmutableConfigurationSection x )
        {
            x.Path.ShouldStartWith( "AppIdentity:Local:F" );
            if( !x.HasChildren ) result.Add( $"{x.Path["AppIdentity:Local:F".Length..].TrimStart( ':' )}={x.Value}" );
            foreach( var c in x.GetChildren() ) Collect( c );
        }
    }

    [Test]
    public void the_values_are_the_ones_that_the_reader_takes()
    {
        const string defaults = """
            { "F": { "SealedSection": false, "Urls": ["a", "b"], "Port": 8080, "Password": { "$SECRET": "P" },
                     "Nested": { "A": "dA", "B": "dB" },
                     "Named": { "X": { "A": "dX", "B": "dXB" }, "Y": { "A": "dY" } },
                     "Passkey": { "RpId": "d", "Names": ["1", "2"] } } }
            """;
        // Not written, or true: everything is inherited.
        string[] inherited = ["Urls:0=a", "Urls:1=b", "Port=8080", "Password:$SECRET=P", "Nested:A=dA", "Nested:B=dB",
                              "Named:X:A=dX", "Named:X:B=dXB", "Named:Y:A=dY", "Passkey:RpId=d", "Passkey:Names:0=1", "Passkey:Names:1=2"];
        Leaves( Effective( "{}", defaults ) ).ShouldBe( inherited );
        Leaves( Effective( """{ "F": true }""", defaults ) ).ShouldBe( inherited );
        Leaves( Effective( """{ "F": {} }""", defaults ) ).ShouldBe( inherited );
        // A list and a secret are taken whole, a nested model and a dictionary are combined; the options too.
        Leaves( Effective( """
            { "F": { "Urls": ["c"], "Password": "clear", "Nested": { "A": "oA" }, "Named": { "X": { "A": "oX" }, "Y": false }, "Passkey": { "Names": ["3"] } } }
            """, defaults ) )
            .ShouldBe( ["Urls:0=c", "Password=clear", "Nested:A=oA", "Nested:B=dB", "Named:X:A=oX", "Named:X:B=dXB", "Named:Y=False",
                        "Passkey:Names:0=3", "Passkey:RpId=d", "Port=8080"] );
    }

    [Test]
    public void it_agrees_with_the_model()
    {
        const string defaults = """{ "F": { "Urls": ["a", "b"], "Port": 8080, "Nested": { "A": "dA", "B": "dB" }, "Named": { "X": { "B": "dXB" }, "Y": {} } } }""";
        const string local = """{ "F": { "Urls": "c,d", "Nested": { "A": "oA" }, "Named": { "X": { "A": "oX" }, "Y": false } } }""";
        var root = ImmutableConfigurationSection.CreateFromJson( "AppIdentity", $$"""{ "Defaults": {{defaults}}, "Local": {{local}} }""" );
        var c = new UserMessageCollector( new CurrentCultureInfo( new TranslationService(), NormalizedCultureInfo.CodeDefault ) );
        ConfigurationModelReader.TryRead<Sample>( root.GetSection( "Local" ), "F", c, allowDefaults: true, out var fromLayers ).ShouldBeTrue();
        ConfigurationModelReader.TryRead<Sample>( Effective( local, defaults ), "AppIdentity:Local:F", c, out var fromEffective ).ShouldBeTrue();
        System.Text.Json.JsonSerializer.Serialize( fromEffective ).ShouldBe( System.Text.Json.JsonSerializer.Serialize( fromLayers ) );
        fromEffective.ShouldNotBeNull().Named.Keys.ShouldBe( ["X"] );
    }

    [Test]
    public void what_is_not_inherited()
    {
        // No layer has it.
        Effective( "{}", "{}" ).ShouldBeNull();
        Leaves( Effective( """{ "F": true }""", "{}" ) ).ShouldBe( ["=True"] );
        Leaves( Effective( """{ "F": {} }""", "{}" ) ).ShouldBe( ["="] );
        // The nearest false wins.
        Leaves( Effective( """{ "F": false }""", """{ "F": { "Port": 1 } }""" ) ).ShouldBe( ["=False"] );
        // The value of one party (an error for the reader).
        Leaves( Effective( """{ "F": { "Port": 1 } }""", """{ "F": { "Address": "x" } }""" ) ).ShouldBe( ["Port=1"] );
        // The slots are the ones of the own section.
        var party = ConfigurationEffectiveSection.Get( ConfigurationModelDescription.Get( typeof( PartyModel ) ),
                                                       [ImmutableConfigurationSection.CreateFromJson( "P", """{ "CKey": true }""" ),
                                                        ImmutableConfigurationSection.CreateFromJson( "D", """{ "Metrics": true }""" )],
                                                       "P" ).ShouldNotBeNull();
        party.GetChildren().Select( x => x.Path ).ShouldBe( ["P:CKey"] );
    }
}
