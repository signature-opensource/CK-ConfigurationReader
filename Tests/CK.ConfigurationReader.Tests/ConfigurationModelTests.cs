using CK.Core;
using NUnit.Framework;
using Shouldly;
using System;
using System.Linq;
using static CK.Testing.MonitorTestHelper;

namespace CK.ConfigurationReader.Tests;

[TestFixture]
public class ConfigurationModelTests
{
    static UserMessageCollector Collector() => new UserMessageCollector( new CurrentCultureInfo( new TranslationService(), NormalizedCultureInfo.CodeDefault ) );

    static ImmutableConfigurationSection Section( string key, string json ) => ImmutableConfigurationSection.CreateFromJson( "Test", key, json );

    static string[] Errors( UserMessageCollector c ) => c.UserMessages.Where( m => m.Level == UserMessageLevel.Error ).Select( m => m.Text ).ToArray();

    [Test]
    public void the_description_is_built_by_reflection()
    {
        var d = ConfigurationModelDescription.Get( typeof( PasskeyModel ) );
        d.ModelType.ShouldBe( typeof( PasskeyModel ) );
        d.Documentation.ShouldBe( "The passkeys of a party (the shape of the Passkey option)." );
        d.Properties.Select( p => p.Name ).ShouldBe( ["RpId", "RpName", "Timeout"] );
        var rpId = d.Find( "rpid" ).ShouldNotBeNull();
        rpId.IsRequired.ShouldBeTrue();
        rpId.Documentation.ShouldBe( "Gets the relying party identifier: a domain name (`example.com` or `localhost`)." );
        d.Find( "RpName" )!.IsNullable.ShouldBeTrue();
        d.Find( "RpName" )!.Documentation.ShouldBe( "Gets the displayed name of the relying party. Defaults to the RpId." );
        d.Find( "Timeout" )!.HasDefault.ShouldBeTrue();
        d.Find( "Timeout" )!.DefaultValue.ShouldBe( TimeSpan.FromMinutes( 5 ) );
        d.Find( "RpName" )!.HasDefault.ShouldBeFalse();

        var root = ConfigurationModelDescription.Get( typeof( RootModel ) );
        // Built once per type.
        ConfigurationModelDescription.Get( typeof( RootModel ) ).ShouldBeSameAs( root );
        root.Find( "Count" )!.Level.ShouldBe( ConfigurationLevel.Run );
        root.Find( "Passkey" )!.Kind.ShouldBe( ConfigurationPropertyKind.Model );
        root.Find( "Passkey" )!.Model.ShouldBeSameAs( d );
        root.Find( "Mode" )!.HasDefault.ShouldBeFalse( "Off is the default of the enum: no initializer to tell." );
        root.Find( "Count" )!.DefaultValue.ShouldBe( 3 );
        root.Find( "Cultures" )!.Kind.ShouldBe( ConfigurationPropertyKind.List );
        root.Find( "Schemes" )!.Kind.ShouldBe( ConfigurationPropertyKind.Dictionary );
        root.Find( "PublicUrl" )!.IsPerDeployment.ShouldBeTrue();
        root.Find( "Kestrel" )!.Kind.ShouldBe( ConfigurationPropertyKind.Opaque );
        ConfigurationModelDescription.Get( typeof( SchemeModel ) ).Find( "ClientSecret" )!.IsSecret.ShouldBeTrue();
    }

    [Test]
    public void the_paths_of_the_secrets_and_of_the_values_per_deployment_are_patterns_in_the_section()
    {
        var root = ConfigurationModelDescription.Get( typeof( RootModel ) );
        // A secret in a nested model of a dictionary, a dictionary of secrets: each item.
        root.GetSecretPaths().ShouldBe( ["Schemes:*:ClientSecret", "ConnectionString", "Databases:*"] );
        root.GetPerDeploymentPaths().ShouldBe( ["PublicUrl"] );
        ConfigurationModelDescription.Get( typeof( SchemeModel ) ).GetSecretPaths().ShouldBe( ["ClientSecret"] );
        ConfigurationModelDescription.Get( typeof( SchemeModel ) ).GetPerDeploymentPaths().ShouldBeEmpty();
    }

    [Test]
    public void a_nullable_secret_is_optional_and_a_secret_may_have_the_template_of_its_development_default()
    {
        var root = ConfigurationModelDescription.Get( typeof( RootModel ) );
        root.GetSecrets().ShouldBe( [new ConfigurationSecretPath( "Schemes:*:ClientSecret", true, null ),
                                     new ConfigurationSecretPath( "ConnectionString", true, "Server=.;Database={Domain}_{AppContext};Integrated Security=True" ),
                                     // An item of a dictionary is required.
                                     new ConfigurationSecretPath( "Databases:*", false, null )] );
        var schema = ConfigurationModelSchema.ToJsonSchema( root );
        schema["properties"]!["ConnectionString"]!["x-ck-devDefault"]!.GetValue<string>().ShouldBe( "Server=.;Database={Domain}_{AppContext};Integrated Security=True" );
        ConfigurationModelDescription.TryGet( typeof( NotASecretWithDevDefault ), out _, out var error ).ShouldBeFalse();
        error.ShouldContain( "only a secret (a ConfigurationSecretValue) has a development default" );
    }

    [Test]
    public void a_model_created_by_others_declares_its_required_keys_with_the_attribute()
    {
        // Created with new, without its values (the engine creates a configurable real object this way).
        var created = new CreatedByOthersModel();
        created.Name.ShouldBe( "" );

        var d = ConfigurationModelDescription.Get( typeof( CreatedByOthersModel ) );
        d.Find( "ConnectionString" )!.IsRequired.ShouldBeTrue();
        d.Find( "Name" )!.IsRequired.ShouldBeTrue();
        d.Find( "Flag" )!.IsRequired.ShouldBeFalse();
        // A required secret is not optional: the builder writes "$SECRET".
        d.GetSecrets().ShouldBe( [new ConfigurationSecretPath( "ConnectionString", false, null )] );
        var schema = ConfigurationModelSchema.ToJsonSchema( d );
        schema["required"]!.AsArray().Select( n => n!.GetValue<string>() ).ShouldBe( ["ConnectionString", "Name"] );

        var c = Collector();
        ConfigurationModelReader.TryRead<CreatedByOthersModel>( Section( "M", """{ "Flag": true }""" ), "M", c, out _ ).ShouldBeFalse();
        Errors( c ).ShouldBe( ["'M:ConnectionString' is required.", "'M:Name' is required."] );

        c = Collector();
        ConfigurationModelReader.TryRead<CreatedByOthersModel>( Section( "M", """{ "ConnectionString": { "$SECRET": "Back:Db" }, "Name": "N" }""" ), "M", c, out var m )
            .ShouldBeTrue( string.Join( ", ", Errors( c ) ) );
        m!.ConnectionString.SecretName.ShouldBe( "Back:Db" );
        m.Name.ShouldBe( "N" );
    }

    sealed class NotASecretWithDevDefault : IConfigurationModel
    {
        [ConfigurationDevDefault( "x" )]
        public string? Name { get; init; }
    }

    [Test]
    public void a_model_is_read_and_its_defaults_kept()
    {
        var c = Collector();
        ConfigurationModelReader.TryRead<PasskeyModel>( Section( "Passkey", """{ "RpId": "Example.COM" }""" ), "Test:Passkey", c, out var m ).ShouldBeTrue();
        m.ShouldNotBeNull();
        m.RpId.ShouldBe( "Example.COM" );
        m.RpName.ShouldBeNull();
        m.Timeout.ShouldBe( TimeSpan.FromMinutes( 5 ) );
        // The derived member: the configured value stays as written.
        m.EffectiveRpName.ShouldBe( "example.com" );
    }

    [Test]
    public void every_error_is_collected_and_fails_closed()
    {
        var c = Collector();
        ConfigurationModelReader.TryRead<PasskeyModel>( Section( "Passkey", """{ "RpName": "X", "Timeout": "soon", "Nope": 1 }""" ), "Test:Passkey", c, out var m ).ShouldBeFalse();
        m.ShouldBeNull();
        Errors( c ).ShouldBe( ["Unknown key 'Test:Passkey:Nope': the keys of 'Test:Passkey' are RpId, RpName, Timeout.",
                               "'Test:Passkey:RpId' is required.",
                               "'Test:Passkey:Timeout' = 'soon': a time span (\"00:05:00\", \"1.00:00:00\") expected."], ignoreOrder: true );
    }

    [Test]
    public void the_reserved_keys_are_not_unknown()
    {
        // The options of the owner of a model are keys of its section.
        var c = Collector();
        ConfigurationModelReader.TryRead<PasskeyModel>( [Section( "Passkey", """{ "RpId": "example.com", "MyOption": true }""" )], "Test:Passkey", c, out var m, ["MyOption"] ).ShouldBeTrue();
        m.ShouldNotBeNull();
        Errors( c ).ShouldBeEmpty();
    }

    [Test]
    public void Validate_runs_once_the_keys_are_read()
    {
        var c = Collector();
        ConfigurationModelReader.TryRead<PasskeyModel>( Section( "Passkey", """{ "RpId": "http://x:80", "Timeout": "00:20:00" }""" ), "Test:Passkey", c, out var m ).ShouldBeFalse();
        Errors( c ).ShouldBe( ["'Test:Passkey:RpId' = 'http://x:80': a domain name is expected.", "'Test:Passkey:Timeout': at most 10 minutes."] );
    }

    [Test]
    public void the_nested_models_and_the_entries_of_a_dictionary_are_validated()
    {
        var c = Collector();
        ConfigurationModelReader.TryRead<RootModel>( Section( "Root", """
            {
              "Passkey": { "RpId": "http://x:80" },
              "Schemes": { "A": { "Authority": "ftp://a", "ClientId": "x" }, "B": { "Authority": "https://b", "ClientId": "y" } }
            }
            """ ), "Root", c, out _ ).ShouldBeFalse();
        Errors( c ).ShouldBe( ["'Test:Root:Passkey:RpId' = 'http://x:80': a domain name is expected.", "'Test:Root:Schemes:A:Authority': https expected."],
                              ignoreOrder: true );
    }

    [Test]
    public void a_secret_value_is_a_value_or_a_handle()
    {
        var c = Collector();
        ConfigurationModelReader.TryRead<RootModel>( Section( "Root", """
            {
              "ConnectionString": { "$SECRET": "Back:Db" },
              "Databases": { "histo": "Server=.;Database=Histo", "other": { "$SECRET": "Back:Other" } }
            }
            """ ), "Root", c, out var m ).ShouldBeTrue( string.Join( ", ", Errors( c ) ) );
        m!.ConnectionString!.Value.IsHandle.ShouldBeTrue();
        m.ConnectionString.Value.SecretName.ShouldBe( "Back:Db" );
        m.ConnectionString.Value.ToString().ShouldBe( """{ "$SECRET": "Back:Db" }""" );
        m.Databases["histo"].Value.ShouldBe( "Server=.;Database=Histo" );
        m.Databases["histo"].ToString().ShouldBe( "***", "A value is never displayed." );
        m.Databases["other"].SecretName.ShouldBe( "Back:Other" );

        c = Collector();
        ConfigurationModelReader.TryRead<RootModel>( Section( "Root", """{ "ConnectionString": { "$SECRET": "not a name" } }""" ), "Root", c, out _ ).ShouldBeFalse();
        Errors( c ).ShouldBe( ["""'Test:Root:ConnectionString' must be a value (a value or a secret handle { "$SECRET": "<Name>" } or { "$SECRET?": "<Name>" } (with an optional "$DEV_DEFAULT")), not a section."""] );

        // A handle may have a development default, nothing else.
        c = Collector();
        ConfigurationModelReader.TryRead<RootModel>( Section( "Root", """{ "ConnectionString": { "$SECRET": "Back:Db", "$DEV_DEFAULT": "Server=.;Integrated Security=True" } }""" ), "Root", c, out m ).ShouldBeTrue();
        m!.ConnectionString!.Value.SecretName.ShouldBe( "Back:Db" );
        // The model knows that there is a default, never its value.
        m.ConnectionString.Value.HasDevDefault.ShouldBeTrue();
        m.ConnectionString.Value.IsOptional.ShouldBeFalse();
        m.ConnectionString.Value.ToString().ShouldNotContain( "Integrated" );
        c = Collector();
        ConfigurationModelReader.TryRead<RootModel>( Section( "Root", """{ "ConnectionString": { "$SECRET": "Back:Db", "Other": "x" } }""" ), "Root", c, out _ ).ShouldBeFalse();
        c = Collector();
        ConfigurationModelReader.TryRead<RootModel>( Section( "Root", """{ "ConnectionString": { "$DEV_DEFAULT": "x" } }""" ), "Root", c, out _ ).ShouldBeFalse();

        // An optional handle, with or without a development default.
        c = Collector();
        ConfigurationModelReader.TryRead<RootModel>( Section( "Root", """{ "ConnectionString": { "$SECRET?": "Back:Db" } }""" ), "Root", c, out m ).ShouldBeTrue( string.Join( ", ", Errors( c ) ) );
        m!.ConnectionString!.Value.SecretName.ShouldBe( "Back:Db" );
        m.ConnectionString.Value.IsOptional.ShouldBeTrue();
        m.ConnectionString.Value.HasDevDefault.ShouldBeFalse();
        m.ConnectionString.Value.ToString().ShouldBe( """{ "$SECRET?": "Back:Db" }""" );
        c = Collector();
        ConfigurationModelReader.TryRead<RootModel>( Section( "Root", """{ "ConnectionString": { "$SECRET?": "Back:Db", "$DEV_DEFAULT": "x" } }""" ), "Root", c, out m ).ShouldBeTrue( string.Join( ", ", Errors( c ) ) );
        m!.ConnectionString!.Value.SecretName.ShouldBe( "Back:Db" );
        m.ConnectionString.Value.IsOptional.ShouldBeTrue();
        m.ConnectionString.Value.HasDevDefault.ShouldBeTrue();
        // Both keys: an error.
        c = Collector();
        ConfigurationModelReader.TryRead<RootModel>( Section( "Root", """{ "ConnectionString": { "$SECRET": "Back:Db", "$SECRET?": "Back:Db" } }""" ), "Root", c, out _ ).ShouldBeFalse();

        // A ConfigurationSecretValue is a secret: its type says it.
        ConfigurationModelDescription.Get( typeof( RootModel ) ).Find( "ConnectionString" )!.IsSecret.ShouldBeTrue();
        ConfigurationModelDescription.Get( typeof( RootModel ) ).Find( "PublicUrl" )!.IsSecret.ShouldBeFalse();
        var schema = ConfigurationModelSchema.ToJsonSchema( ConfigurationModelDescription.Get( typeof( RootModel ) ) );
        schema["properties"]!["ConnectionString"]!["type"]!.GetValue<string>().ShouldBe( "string" );
        schema["properties"]!["ConnectionString"]!["x-ck-secret"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Test]
    public void the_values_are_read_key_by_key_along_the_layers()
    {
        // The party's own section, then its "Defaults" (the nearest first).
        var party = Section( "Root", """
            { "Count": 7, "Passkey": { "RpName": "Mine" }, "Schemes": { "A": { "ClientId": "a2" } }, "Lifetimes": { "Password": "00:10:00" } }
            """ );
        var defaults = Section( "Root", """
            {
              "Mode": "strict",
              "Cultures": "fr, en",
              "Passkey": { "RpId": "example.com", "RpName": "Default" },
              "Schemes": { "A": { "Authority": "https://a.example.com", "ClientId": "a1" }, "B": { "Authority": "https://b.example.com", "ClientId": "b" } },
              "Kestrel": { "Endpoints": { "Http": { "Url": "http://localhost:5000" } } },
              "Lifetimes": { "Password": "00:01:00", "Weak": "0" }
            }
            """ );
        var c = Collector();
        ConfigurationModelReader.TryRead<RootModel>( [party, defaults], "Root", c, out var m ).ShouldBeTrue( string.Join( ", ", Errors( c ) ) );
        m.ShouldNotBeNull();
        m.Count.ShouldBe( 7 );
        m.Mode.ShouldBe( Mode.Strict );
        m.Cultures.ShouldBe( ["fr", "en"] );
        m.Passkey.ShouldNotBeNull().RpId.ShouldBe( "example.com" );
        m.Passkey.RpName.ShouldBe( "Mine" );
        m.Schemes.Keys.ShouldBe( ["A", "B"], ignoreOrder: true );
        m.Schemes["a"].ClientId.ShouldBe( "a2" );
        m.Schemes["A"].Authority.ShouldBe( new Uri( "https://a.example.com" ) );
        m.Kestrel.ShouldNotBeNull()["Endpoints:Http:Url"].ShouldBe( "http://localhost:5000" );
        // A dictionary of values: entry by entry, the value of the nearest layer.
        m.Lifetimes.Count.ShouldBe( 2 );
        m.Lifetimes["password"].ShouldBe( TimeSpan.FromMinutes( 10 ) );
        m.Lifetimes["Weak"].ShouldBe( TimeSpan.Zero );
    }

    [Test]
    public void an_entry_of_a_dictionary_of_values_is_a_value()
    {
        var c = Collector();
        ConfigurationModelReader.TryRead<RootModel>( Section( "Root", """{ "Lifetimes": { "A": "soon", "B": { "X": 1 } } }""" ), "Root", c, out _ ).ShouldBeFalse();
        var errors = Errors( c );
        errors.Length.ShouldBe( 2 );
        errors.ShouldContain( e => e.StartsWith( "'Test:Root:Lifetimes:A' = 'soon': a time span" ) );
        errors.ShouldContain( e => e.StartsWith( "'Test:Root:Lifetimes:B' must be a value (a time span" ) && e.EndsWith( "not a section." ) );
    }

    [Test]
    public void a_model_without_section_has_its_defaults_or_misses_its_required_keys()
    {
        var c = Collector();
        ConfigurationModelReader.TryRead<RootModel>( (ImmutableConfigurationSection?)null, "Root", c, out var root ).ShouldBeTrue();
        root.ShouldNotBeNull().Count.ShouldBe( 3 );
        root.Cultures.ShouldBeEmpty();
        ConfigurationModelReader.TryRead<PasskeyModel>( (ImmutableConfigurationSection?)null, "Root:Passkey", c, out _ ).ShouldBeFalse();
        Errors( c ).ShouldBe( ["'Root:Passkey:RpId' is required."] );
    }

    [Test]
    public void the_Defaults_of_a_dictionary_of_models_is_not_an_entry()
    {
        // "Defaults" is reserved: in a dictionary of models, it holds the defaults of the entries (pulled by the readers
        // anchored on an entry), it is not an entry.
        var root = Section( "Root", """
            { "Schemes": { "Defaults": { "Authority": "https://d.example.com" }, "A": { "Authority": "https://a.example.com", "ClientId": "a" } } }
            """ );
        var c = Collector();
        ConfigurationModelReader.TryRead<RootModel>( [root], "Root", c, out var m ).ShouldBeTrue( string.Join( ", ", Errors( c ) ) );
        m.ShouldNotBeNull().Schemes.Keys.ShouldBe( ["A"] );
        // The JSON Schema accepts it.
        var schema = ConfigurationModelSchema.ToJsonSchema( ConfigurationModelDescription.Get( typeof( RootModel ) ) );
        schema["properties"]!["Schemes"]!["properties"]![ConfigurationSectionExtension.DefaultsKey]!["x-ck-defaults"]!.GetValue<bool>().ShouldBeTrue();
        // A dictionary of values has no sections below: no "Defaults" (but it can be sealed).
        schema["properties"]!["Lifetimes"]!["properties"]!.AsObject().Select( kv => kv.Key ).ShouldBe( [ConfigurationModelReader.SealedSectionKey] );
    }

    [Test]
    public void the_JSON_Schema()
    {
        var schema = ConfigurationModelSchema.ToJsonSchema( ConfigurationModelDescription.Get( typeof( RootModel ) ) );
        TestHelper.Monitor.Info( schema.ToJsonString() );
        schema["$schema"]!.GetValue<string>().ShouldBe( ConfigurationModelSchema.Dialect );
        schema["additionalProperties"]!.GetValue<bool>().ShouldBeFalse();
        var props = schema["properties"]!;
        props["Count"]!["type"]!.GetValue<string>().ShouldBe( "integer" );
        props["Count"]!["x-ck-level"]!.GetValue<string>().ShouldBe( "Run" );
        props["Mode"]!["enum"]!.AsArray().Select( n => n!.GetValue<string>() ).ShouldBe( ["Off", "Lax", "Strict"] );
        props["PublicUrl"]!["x-ck-perDeployment"]!.GetValue<bool>().ShouldBeTrue();
        props["Lifetimes"]!["additionalProperties"]!["x-ck-format"]!.GetValue<string>().ShouldBe( "timespan" );
        props["Kestrel"]!["$ref"]!.GetValue<string>().ShouldBe( "https://json.schemastore.org/appsettings.json#/definitions/kestrel" );
        props["Passkey"]!["$ref"]!.GetValue<string>().ShouldBe( "#/$defs/CK.ConfigurationReader.Tests.PasskeyModel" );
        var passkey = schema["$defs"]!["CK.ConfigurationReader.Tests.PasskeyModel"]!;
        passkey["required"]!.AsArray().Select( n => n!.GetValue<string>() ).ShouldBe( ["RpId"] );
        var scheme = schema["$defs"]!["CK.ConfigurationReader.Tests.SchemeModel"]!;
        scheme["properties"]!["ClientSecret"]!["x-ck-secret"]!.GetValue<bool>().ShouldBeTrue();
        scheme["properties"]!["Authority"]!["format"]!.GetValue<string>().ShouldBe( "uri" );
        var timeout = schema["$defs"]!["CK.ConfigurationReader.Tests.PasskeyModel"]!["properties"]!["Timeout"]!;
        timeout["x-ck-format"]!.GetValue<string>().ShouldBe( "timespan" );
        timeout["default"]!.GetValue<string>().ShouldBe( "00:05:00" );
    }

    [Test]
    public void the_description_is_found_or_the_error_says_why()
    {
        ConfigurationModelDescription.TryGet( typeof( PasskeyModel ), out var d, out var error ).ShouldBeTrue();
        d.ShouldBeSameAs( ConfigurationModelDescription.Get( typeof( PasskeyModel ) ) );
        error.ShouldBeNull();

        ConfigurationModelDescription.TryGet( typeof( NotAModel ), out d, out error ).ShouldBeFalse();
        d.ShouldBeNull();
        error.ShouldContain( "must be a concrete class that implements IConfigurationModel" );

        ConfigurationModelDescription.TryGet( typeof( UnsupportedModel ), out d, out error ).ShouldBeFalse();
        error.ShouldContain( "'Stream'" );
        error.ShouldContain( "unsupported type" );
    }

    [Test]
    public void a_NoDefaults_property_is_read_on_the_own_section_only()
    {
        var d = ConfigurationModelDescription.Get( typeof( AnchorsModel ) );
        d.Find( "Anchors" ).ShouldNotBeNull().IsNoDefaults.ShouldBeTrue();
        d.Find( "Days" ).ShouldNotBeNull().IsNoDefaults.ShouldBeFalse();

        // The own section has it: the regular key still comes from the defaults.
        var c = Collector();
        ConfigurationModelReader.TryRead<AnchorsModel>( [Section( "KM", """{ "Anchors": { "A/$X": "1" } }""" ), Section( "KM", """{ "Days": 10 }""" )], "KM", c, out var m ).ShouldBeTrue();
        m.ShouldNotBeNull().Anchors.ShouldNotBeNull()["A/$X"].ShouldBe( "1" );
        m.Days.ShouldBe( 10 );

        // A "Defaults" can't set it, whether the own section has it or not.
        c = Collector();
        ConfigurationModelReader.TryRead<AnchorsModel>( [null, Section( "KM", """{ "Anchors": { "A/$X": "1" } }""" )], "KM", c, out _ ).ShouldBeFalse();
        Errors( c ).ShouldContain( e => e.Contains( "'Anchors' is read on its owner's own section only" ) );
    }

    [Test]
    public void a_lenient_reading_reports_what_it_can_default_as_warnings()
    {
        var d = ConfigurationModelDescription.Get( typeof( AnchorsModel ) );
        // An unreadable value keeps its default, an unknown key is ignored: warnings.
        var c = Collector();
        var m = (AnchorsModel?)ConfigurationModelReader.TryRead( d, [Section( "KM", """{ "Days": "many", "Nope": 1 }""" )], "KM", c, lenient: true );
        m.ShouldNotBeNull().Days.ShouldBe( 30 );
        Errors( c ).ShouldBeEmpty();
        c.UserMessages.Count( x => x.Level == UserMessageLevel.Warn ).ShouldBe( 2 );
        // Not lenient: errors, no model.
        c = Collector();
        ConfigurationModelReader.TryRead( d, [Section( "KM", """{ "Days": "many" }""" )], "KM", c ).ShouldBeNull();
        Errors( c ).ShouldHaveSingleItem();
        // A value that the levels above can't set stays an error.
        c = Collector();
        ConfigurationModelReader.TryRead( d, [null, Section( "KM", """{ "Anchors": { "A/$X": "1" } }""" )], "KM", c, lenient: true ).ShouldBeNull();
    }

    [Test]
    public void the_Compile_view_reads_the_Compile_values_only()
    {
        var section = Section( "B", """
            {
              "RequestPath": "/app",
              "Cultures": "fr, en",
              "Count": 12,
              "Nested": { "Port": 8080, "Name": "N" }
            }
            """ );
        // The build: the missing required Address (an Init value) is not an error, the model is not validated.
        var c = Collector();
        ConfigurationModelReader.TryReadCompileView<BuildModel>( [section], "B", c, out var m ).ShouldBeTrue();
        Errors( c ).ShouldBeEmpty();
        m.ShouldNotBeNull();
        m.RequestPath.ShouldBe( "/app" );
        m.Cultures.ShouldBe( ["fr", "en"] );
        m.Address.ShouldBeNull();
        m.Count.ShouldBe( 3, "A Run value keeps its default." );
        m.Nested.ShouldNotBeNull().Port.ShouldBe( 8080 );
        m.Nested.Name.ShouldBe( "default", "An Init value of a nested model keeps its default." );
        // An unknown key is still a problem.
        c = Collector();
        ConfigurationModelReader.TryReadCompileView<BuildModel>( [Section( "B", """{ "Nope": 1 }""" )], "B", c, out _ ).ShouldBeFalse();
        // The whole model: the required Address is missing.
        c = Collector();
        ConfigurationModelReader.TryRead<BuildModel>( [section], "B", c, out _ ).ShouldBeFalse();
        Errors( c ).ShouldBe( ["'B:Address' is required."] );
    }

    [Test]
    public void the_configuration_of_a_type_is_a_model()
    {
        ConfigurationOwner.TryGet( typeof( OwnerWithModel ), out var model, out var error ).ShouldBeTrue( error );
        model.ShouldBe( typeof( BuildModel ) );

        // A model is its own model.
        ConfigurationOwner.TryGet( typeof( PasskeyModel ), out model, out error ).ShouldBeTrue( error );
        model.ShouldBe( typeof( PasskeyModel ) );
        ConfigurationOwner.TryGet( typeof( BuildModel ), out model, out error ).ShouldBeTrue( error );
        model.ShouldBe( typeof( BuildModel ), "Its [Compile] properties are the ones of a model." );

        // A type without a model has no configuration.
        ConfigurationOwner.TryGet( typeof( NotAModel ), out model, out error ).ShouldBeTrue( error );
        model.ShouldBeNull();

        // A level is declared on a property of a model only.
        ConfigurationOwner.TryGet( typeof( OwnerWithProperties ), out model, out error ).ShouldBeFalse();
        model.ShouldBeNull();
        error.ShouldContain( "OwnerWithProperties.ParallelRunnerCount' declares a configuration level" );
        error.ShouldContain( "a level is declared on a property of a model only" );

        // A model is a concrete class that implements IConfigurationModel.
        ConfigurationOwner.IsModel( typeof( BaseModel ) ).ShouldBeTrue();
        ConfigurationOwner.IsModel( typeof( IConfigurationModel ) ).ShouldBeFalse();
        ConfigurationOwner.IsModel( typeof( NotAModel ) ).ShouldBeFalse();

        ConfigurationOwner.TryGet( typeof( OwnerWithBoth ), out _, out error ).ShouldBeFalse();
        error.ShouldContain( "a level is declared on a property of a model only" );
        ConfigurationOwner.TryGet( typeof( OwnerWithTwoModels ), out _, out error ).ShouldBeFalse();
        error.ShouldContain( "has 2 configuration model parameters ('a', 'b')" );
        ConfigurationOwner.TryGet( typeof( OwnerWithTwoConstructors ), out _, out error ).ShouldBeFalse();
        error.ShouldContain( "has 2 public constructors" );
    }

    [Test]
    public void the_run_values_of_a_model_are_its_Run_properties_and_the_ones_of_its_nested_models()
    {
        ConfigurationRunValue.TryCollect( ConfigurationModelDescription.Get( typeof( RunModel ) ), out var values, out var error ).ShouldBeTrue( error );
        values.Select( v => v.Path ).ShouldBe( ["RunnerCount", "Options:Delay", "Options:Label"] );
        values[1].Names.ShouldBe( ["Options", "Delay"] );
        values[1].ValueType.ShouldBe( typeof( TimeSpan ) );
        values[2].ValueType.ShouldBe( typeof( string ) );

        // A model without run value.
        ConfigurationRunValue.TryCollect( ConfigurationModelDescription.Get( typeof( PasskeyModel ) ), out values, out error ).ShouldBeTrue( error );
        values.ShouldBeEmpty();
    }

    [Test]
    public void a_run_value_is_a_basic_value_with_a_setter_at_a_fixed_path()
    {
        ConfigurationRunValue.TryCollect( ConfigurationModelDescription.Get( typeof( BadRunModel ) ), out var values, out var error ).ShouldBeFalse();
        values.ShouldBeEmpty();
        var errors = error.ShouldNotBeNull().Split( Environment.NewLine );
        errors.Length.ShouldBe( 5 );
        errors.ShouldContain( e => e.Contains( "BadRunModel.Nested' must be a basic value" ) );
        errors.ShouldContain( e => e.Contains( "BadRunModel.InitOnly' must have a public getter and a public setter (set, not init)" ) );
        errors.ShouldContain( e => e.Contains( "BadRunModel.Nullable' must be a basic value" ) );
        errors.ShouldContain( e => e.Contains( "BadRunModel.Secret' must be a basic value" ) );
        errors.ShouldContain( e => e.Contains( "BadRunModel.List' must be a basic value" ) );

        ConfigurationRunValue.TryCollect( ConfigurationModelDescription.Get( typeof( RunInListModel ) ), out _, out error ).ShouldBeFalse();
        error.ShouldContain( "RunOptionsModel.Delay' is in a list or in a dictionary ('Items'): a run value has a fixed path." );
    }

    [Test]
    public void a_setter_that_rejects_its_value_is_an_error_of_the_reading()
    {
        var c = Collector();
        ConfigurationModelReader.TryRead<ValidatingSetterModel>( [Section( "V", """{ "Count": 3 }""" )], "V", c, out var model ).ShouldBeTrue();
        model.ShouldNotBeNull().Count.ShouldBe( 3 );

        ConfigurationModelReader.TryRead<ValidatingSetterModel>( [Section( "V", """{ "Count": 0 }""" )], "V", c, out model ).ShouldBeFalse();
        model.ShouldBeNull();
        Errors( c ).ShouldHaveSingleItem().ShouldStartWith( "Invalid configuration of 'V': Count must be positive." );
    }

    [Test]
    public void a_value_of_the_build_is_refused_in_the_configuration_and_read_at_run_time()
    {
        var d = ConfigurationModelDescription.Get( typeof( BuildOutputModel ) );
        d.Properties.Where( p => p.IsBuildOutput ).Select( p => p.Name ).ShouldBe( ["Computed", "Facts"], ignoreOrder: true );
        ConfigurationModelDescription.TryGet( typeof( InvalidBuildOutputModel ), out _, out var error ).ShouldBeFalse();
        error.ShouldContain( "has a [ConfigurationBuildOutput]: it must be [Compile] and not required" );

        var own = Section( "B", """{ "Source": "s", "Computed": "c" }""" );
        var above = Section( "D", """{ "Facts": { "Admin": "" } }""" );
        // The build: refused at any level.
        var c = Collector();
        ConfigurationModelReader.TryReadCompileView<BuildOutputModel>( [own, above], "B", c, out _ ).ShouldBeFalse();
        Errors( c ).ShouldBe( ["'Test:B:Computed' is written by the build, never by the configuration: remove it.",
                               "'Test:D:Facts' is written by the build, never by the configuration: remove it."], ignoreOrder: true );
        c = Collector();
        ConfigurationModelReader.TryReadCompileView<BuildOutputModel>( [Section( "B", """{ "Source": "s" }""" )], "B", c, out var m ).ShouldBeTrue();
        m.ShouldNotBeNull().Source.ShouldBe( "s" );
        // It is no key that a configuration can write.
        c = Collector();
        ConfigurationModelReader.TryReadCompileView<BuildOutputModel>( [Section( "B", """{ "Nope": 1 }""" )], "B", c, out _ ).ShouldBeFalse();
        Errors( c ).ShouldHaveSingleItem().ShouldEndWith( "the keys of 'Test:B' are Source." );
        // The run time reads what the build wrote.
        c = Collector();
        ConfigurationModelReader.TryRead<BuildOutputModel>( [own, above], "B", c, out m ).ShouldBeTrue();
        m.ShouldNotBeNull().Computed.ShouldBe( "c" );
        m.Facts.Keys.ShouldBe( ["Admin"] );

        var p = ConfigurationModelSchema.ToJsonSchema( d )["properties"]!;
        p["Computed"]!["readOnly"]!.GetValue<bool>().ShouldBeTrue();
        p["Computed"]!["x-ck-buildOutput"]!.GetValue<bool>().ShouldBeTrue();
        p["Source"]!["readOnly"].ShouldBeNull();
        ConfigurationModelMarkdown.AppendTable( new System.Text.StringBuilder(), d, m, null ).ToString().ShouldNotContain( "Computed" );
    }

    [Test]
    public void the_documentation_keeps_its_paragraphs_and_its_lists()
    {
        var d = ConfigurationModelDescription.Get( typeof( DocumentedModel ) );
        d.Documentation.ShouldBe( "A model with a structured documentation.\n\nIts second paragraph." );
        d.Find( "Mode" )!.Documentation.ShouldBe( "The mode. It is one of:\n\n"
                                                  + "- A plain `item`.\n"
                                                  + "- Off: Nothing, see Steps.\n"
                                                  + "- Alone\n"
                                                  + "- One. Two.\n"
                                                  + "  1. First.\n"
                                                  + "  2. Second.\n\n"
                                                  + "After the list." );
        d.Find( "Steps" )!.Documentation.ShouldBe( "1. Do this then that.\n2. Done." );
        // The JSON Schema has the same text.
        ConfigurationModelSchema.ToJsonSchema( d )["properties"]!["Steps"]!["description"]!.GetValue<string>().ShouldBe( d.Find( "Steps" )!.Documentation );
    }

    [Test]
    public void a_real_object_is_configurable_only_as_its_own_model()
    {
        ConfigurationOwner.TryGet( typeof( RealObjectModel ), out var model, out var error ).ShouldBeTrue( error );
        model.ShouldBe( typeof( RealObjectModel ) );

        ConfigurationOwner.TryGet( typeof( RealObjectWithModel ), out model, out error ).ShouldBeFalse();
        model.ShouldBeNull();
        error.ShouldContain( "a real object is configurable only as its own model" );

        ConfigurationOwner.TryGet( typeof( RealObjectWithProperties ), out model, out error ).ShouldBeFalse();
        model.ShouldBeNull();
        error.ShouldContain( "a level is declared on a property of a model only" );
    }

    [Test]
    public void a_model_has_the_properties_of_its_base_and_its_Validate_calls_the_base_one()
    {
        var d = ConfigurationModelDescription.Get( typeof( DerivedModel ) );
        d.Properties.Select( p => p.Name ).ShouldBe( ["Extra", "Name", "Level"], ignoreOrder: true );
        d.Find( "Level" )!.Level.ShouldBe( ConfigurationLevel.Compile );
        d.Find( "Name" )!.Documentation.ShouldBe( "Gets the name." );

        var c = Collector();
        ConfigurationModelReader.TryRead<DerivedModel>( [Section( "D", """{ "Name": "n", "Level": 3, "Extra": 4 }""" )], "D", c, out var m ).ShouldBeTrue();
        m.ShouldNotBeNull().Name.ShouldBe( "n" );
        m.Level.ShouldBe( 3 );
        m.Extra.ShouldBe( 4 );

        // The base validation and the derived one.
        c = Collector();
        ConfigurationModelReader.TryRead<DerivedModel>( [Section( "D", """{ "Name": "", "Extra": -1 }""" )], "D", c, out _ ).ShouldBeFalse();
        Errors( c ).ShouldBe( ["'D:Name' is empty.", "'D:Extra' is negative."] );
    }
}
