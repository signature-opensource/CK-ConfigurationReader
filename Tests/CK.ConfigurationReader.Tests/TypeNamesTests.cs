using CK.CodeGen;
using CK.Core;
using CK.Setup;
using NUnit.Framework;
using Shouldly;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using static CK.Testing.MonitorTestHelper;

namespace CK.ConfigurationReader.Tests;

[TestFixture]
public class TypeNamesTests
{
    static UserMessageCollector Collector() => new UserMessageCollector( new CurrentCultureInfo( new TranslationService(), NormalizedCultureInfo.CodeDefault ) );

    static ImmutableConfigurationSection Section( string key, string json ) => ImmutableConfigurationSection.CreateFromJson( "Test", key, json );

    static string[] Errors( UserMessageCollector c ) => c.UserMessages.Where( m => m.Level == UserMessageLevel.Error ).Select( m => m.Text ).ToArray();

    [Test]
    public void a_list_of_type_names_written_as_a_string_is_one_entry()
    {
        var c = Collector();
        ConfigurationModelReader.TryRead<TypeNamesModel>( Section( "Root", """
            { "Types": "*, CK.IO.Actor", "ExcludedTypes": [ "CK.IO.ICreateUserCommand, CK.IO.User", "AllExchangeable" ], "Cultures": "fr, en" }
            """ ), "Root", c, out var m ).ShouldBeTrue( string.Join( ", ", Errors( c ) ) );
        m.ShouldNotBeNull();
        m.Types.ShouldBe( ["*, CK.IO.Actor"] );
        m.ExcludedTypes.ShouldBe( ["CK.IO.ICreateUserCommand, CK.IO.User", "AllExchangeable"] );
        // A list of values is still a comma separated string.
        m.Cultures.ShouldBe( ["fr", "en"] );

        // An empty string is an empty list (the .NET configuration represents an empty array by an empty value).
        ConfigurationModelReader.TryRead<TypeNamesModel>( Section( "Root", """{ "Types": "" }""" ), "Root", c, out m ).ShouldBeTrue();
        m.ShouldNotBeNull().Types.ShouldBeEmpty();
    }

    [Test]
    public void the_description_and_the_JSON_Schema_of_a_list_of_type_names()
    {
        var d = ConfigurationModelDescription.Get( typeof( TypeNamesModel ) );
        d.Find( "Types" )!.IsTypeNames.ShouldBeTrue();
        d.Find( "ExcludedTypes" )!.IsTypeNames.ShouldBeTrue();
        d.Find( "Cultures" )!.IsTypeNames.ShouldBeFalse();

        var schema = ConfigurationModelSchema.ToJsonSchema( d );
        var types = schema["properties"]!["Types"]!["anyOf"]!.AsArray();
        types[0]!["type"]!.GetValue<string>().ShouldBe( "array" );
        types[0]!["items"]!["x-ck-format"]!.GetValue<string>().ShouldBe( "typeName" );
        types[1]!["type"]!.GetValue<string>().ShouldBe( "string" );
        types[1]!["x-ck-format"]!.GetValue<string>().ShouldBe( "typeName" );
        schema["properties"]!["Cultures"]!["anyOf"]![1]!["x-ck-format"].ShouldBeNull();

        ConfigurationModelDescription.TryGet( typeof( BadTypeNamesModel ), out _, out var error ).ShouldBeFalse();
        error.ShouldNotBeNull().ShouldContain( "has a [ConfigurationTypeNames]: only a list of strings holds type names." );
    }

    [Test]
    public void the_generated_description_keeps_the_type_names()
    {
        var workspace = CodeWorkspace.Create();
        workspace.EnsureAssemblyReference( typeof( TypeNamesModel ) );
        workspace.EnsureAssemblyReference( typeof( ConfigurationModelDescription ) );
        workspace.EnsureAssemblyReference( typeof( System.Collections.Immutable.ImmutableArray ) );
        var host = workspace.Global.FindOrCreateNamespace( "CK._g" ).CreateType( "public static class Host" );
        var writer = new ConfigurationModelCodeWriter( host );
        writer.TryGetDescription( TestHelper.Monitor, typeof( TypeNamesModel ), out var model ).ShouldBeTrue();
        host.Append( "public static global::CK.Core.ConfigurationModelDescription Model => " ).Append( model! ).Append( ";" ).NewLine();

        var path = Path.Combine( TestHelper.TestProjectFolder, "bin", "Generated", $"TypeNames{Guid.NewGuid():N}.dll" );
        Directory.CreateDirectory( Path.GetDirectoryName( path )! );
        var r = new CK.CodeGen.CodeGenerator( CodeWorkspace.Factory ).Generate( workspace, path, skipCompilation: false, loader: Assembly.LoadFrom );
        r.LogResult( TestHelper.Monitor );
        r.Success.ShouldBeTrue();
        var d = (ConfigurationModelDescription)r.Assembly!.GetType( "CK._g.Host" ).ShouldNotBeNull().GetProperty( "Model" )!.GetValue( null )!;
        d.Properties.Select( p => (p.Name, p.IsTypeNames) ).ShouldBe( [("Types", true), ("ExcludedTypes", true), ("Cultures", false)] );

        var c = Collector();
        var m = (TypeNamesModel?)ConfigurationModelReader.TryRead( d, [Section( "Root", """{ "Types": "*, CK.IO.Actor" }""" )], "Test:Root", c );
        m.ShouldNotBeNull().Types.ShouldBe( ["*, CK.IO.Actor"] );
    }
}
