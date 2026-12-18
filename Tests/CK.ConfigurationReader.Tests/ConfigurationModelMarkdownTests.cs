using CK.Core;
using NUnit.Framework;
using Shouldly;
using System;
using System.Text;

namespace CK.ConfigurationReader.Tests;

[TestFixture]
public class ConfigurationModelMarkdownTests
{
    [Test]
    public void a_model_is_a_table_with_its_defaults_marked()
    {
        var b = new StringBuilder();
        ConfigurationModelMarkdown.AppendTable( b,
                                                ConfigurationModelDescription.Get( typeof( PasskeyModel ) ),
                                                new PasskeyModel { RpId = "example.com" },
                                                ["rpid"] );
        b.ToString().ReplaceLineEndings( "\n" ).ShouldBe( """
            | Key | Value |
            |---|---|
            | RpId | `example.com` |
            | RpName | *(none)* *(default)* |
            | Timeout | `00:05:00` *(default)* |

            """.ReplaceLineEndings( "\n" ) );
    }

    [Test]
    public void a_secret_is_never_written()
    {
        var b = new StringBuilder();
        ConfigurationModelMarkdown.AppendTable( b,
                                                ConfigurationModelDescription.Get( typeof( SchemeModel ) ),
                                                new SchemeModel { Authority = new Uri( "https://idp.example.com" ), ClientId = "a|b", ClientSecret = ConfigurationSecretValue.FromValue( "S3cr3t" ) },
                                                null );
        var text = b.ToString();
        text.ShouldNotContain( "S3cr3t" );
        text.ShouldContain( "| ClientSecret | *(secret)* |" );
        text.ShouldContain( "| Authority | `https://idp.example.com/` |" );
        text.ShouldContain( @"| ClientId | `a\|b` |", customMessage: "A pipe is escaped." );
    }

    [Test]
    public void a_secret_value_shows_its_handle_only()
    {
        var d = ConfigurationModelDescription.Get( typeof( RootModel ) );
        var b = new StringBuilder();
        ConfigurationModelMarkdown.AppendTable( b, d, new RootModel { ConnectionString = ConfigurationSecretValue.FromHandle( "Db" ) }, null );
        b.ToString().ShouldContain( "| ConnectionString | `$SECRET:Db` |" );
        // A development default is said, never written.
        b.Clear();
        ConfigurationModelMarkdown.AppendTable( b, d, new RootModel { ConnectionString = ConfigurationSecretValue.FromHandle( "Db", hasDevDefault: true ) }, null );
        b.ToString().ShouldContain( "| ConnectionString | `$SECRET:Db` (with a development default) |" );
        // An optional handle.
        b.Clear();
        ConfigurationModelMarkdown.AppendTable( b, d, new RootModel { ConnectionString = ConfigurationSecretValue.FromHandle( "Db", isOptional: true ) }, null );
        b.ToString().ShouldContain( "| ConnectionString | `$SECRET?:Db` |" );
        b.Clear();
        ConfigurationModelMarkdown.AppendTable( b, d, new RootModel { ConnectionString = ConfigurationSecretValue.FromValue( "Password=P4ss" ) }, null );
        b.ToString().ShouldNotContain( "P4ss", customMessage: "A secret value is never written." );
        b.ToString().ShouldContain( "| ConnectionString | *(secret)* |" );
        // A nested model that holds a secret is not written as JSON.
        b.Clear();
        var schemes = new System.Collections.Generic.Dictionary<string, SchemeModel>
        {
            ["Test"] = new SchemeModel { Authority = new Uri( "https://idp.example.com" ), ClientId = "c", ClientSecret = ConfigurationSecretValue.FromValue( "S3cr3t" ) }
        };
        ConfigurationModelMarkdown.AppendTable( b, d, new RootModel { Schemes = schemes }, null );
        b.ToString().ShouldNotContain( "S3cr3t" );
        b.ToString().ShouldContain( "| Schemes | *(contains secrets)* |" );
    }

    [Test]
    public void the_Compile_view_writes_the_Compile_properties_only()
    {
        var d = ConfigurationModelDescription.Get( typeof( BuildModel ) );
        var b = new StringBuilder();
        var model = new BuildModel { Address = "x", RequestPath = "/app", Nested = new NestedBuildModel { Port = 8080 } };
        ConfigurationModelMarkdown.AppendTable( b, d, model, ["RequestPath", "Nested"], compileView: true );
        var text = b.ToString();
        text.ShouldContain( "| RequestPath | `/app` |" );
        text.ShouldContain( "| Cultures | *(empty)* *(default)* |" );
        // A nested model with Compile values.
        text.ShouldContain( "| Nested | " );
        text.ShouldNotContain( "Address" );
        text.ShouldNotContain( "Count" );
    }

    [TestCase( """{ "Frontier": "Editor" }""", """`"Editor"`""" )]
    [TestCase( """{ "Frontier": [ "*, A", "B" ] }""", """`["*, A","B"]`""" )]
    [TestCase( """{ "Frontier": { "Types": [ "*, A" ], "ExcludedTypes": [ "A.X, A" ] } }""", """`{"Types":["*, A"],"ExcludedTypes":["A.X, A"]}`""" )]
    public void an_opaque_section_is_written_as_its_JSON( string json, string expected )
    {
        // An opaque section is not a model: written as JSON, it would be the section object (its key, its path, its value).
        var root = ImmutableConfigurationSection.CreateFromJson( "Root", json );
        var c = new UserMessageCollector( new CurrentCultureInfo( new TranslationService(), NormalizedCultureInfo.CodeDefault ) );
        ConfigurationModelReader.TryRead<OpaqueModel>( [root], "Root", c, out var model ).ShouldBeTrue();
        var b = new StringBuilder();
        ConfigurationModelMarkdown.AppendTable( b, ConfigurationModelDescription.Get( typeof( OpaqueModel ) ), model.ShouldNotBeNull(), null );
        b.ToString().ShouldContain( $"| Frontier | {expected} |" );
    }

    [Test]
    public void the_slots_of_a_nested_model_are_their_keys()
    {
        // The slots are sections of the configuration: written as JSON, a nested model would dump them (their path, their
        // value). They are their keys, a disabled one marked, as in the row of a slots property.
        var root = ImmutableConfigurationSection.CreateFromJson( "AppIdentity", """
            { "Local": { "PublicUrl": "https://example.com", "HttpEndpoint": { "Port": 8080 }, "Metrics": false } }
            """ );
        var c = new UserMessageCollector( new CurrentCultureInfo( new TranslationService(), NormalizedCultureInfo.CodeDefault ) );
        ConfigurationModelReader.TryRead<HostModel>( [root], "AppIdentity", c, out var host ).ShouldBeTrue();
        var b = new StringBuilder();
        ConfigurationModelMarkdown.AppendTable( b, ConfigurationModelDescription.Get( typeof( HostModel ) ), host.ShouldNotBeNull(), null );
        var text = b.ToString();
        text.ShouldNotContain( "AppIdentity:Local" );
        text.ShouldContain( """
            | Local | `{"PublicUrl":"https://example.com","DefaultAssembly":null,"Features":["HttpEndpoint","Metrics (off)"]}` |
            """ );
    }
}
