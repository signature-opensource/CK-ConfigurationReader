using CK.Core;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;

namespace CK.ConfigurationReader.Tests;

/// <summary>
/// The passkeys of a party (the shape of the Passkey option).
/// </summary>
public sealed class PasskeyModel : IConfigurationModel
{
    /// <summary>
    /// Gets the relying party identifier: a domain name (<c>example.com</c> or <c>localhost</c>).
    /// </summary>
    public required string RpId { get; init; }

    /// <summary>
    /// Gets the displayed name of the relying party. Defaults to the <see cref="RpId"/>.
    /// </summary>
    public string? RpName { get; init; }

    /// <summary>
    /// Gets the timeout of a ceremony.
    /// </summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes( 5 );

    /// <summary>
    /// The effective name: a derived member, not a key.
    /// </summary>
    public string EffectiveRpName => RpName ?? RpId.ToLowerInvariant();

    public void Validate( IConfigurationValidationContext context )
    {
        if( Uri.CheckHostName( RpId.Trim() ) != UriHostNameType.Dns ) context.Error( $"'{context.Path}:RpId' = '{RpId}': a domain name is expected." );
        if( Timeout <= TimeSpan.Zero || Timeout > TimeSpan.FromMinutes( 10 ) ) context.Error( $"'{context.Path}:Timeout': at most 10 minutes." );
    }
}

public enum Mode
{
    Off,
    Lax,
    Strict
}

/// <summary>
/// A scheme of a provider.
/// </summary>
public sealed class SchemeModel : IConfigurationModel
{
    public required Uri Authority { get; init; }

    public required string ClientId { get; init; }

    public ConfigurationSecretValue? ClientSecret { get; init; }

    public void Validate( IConfigurationValidationContext context )
    {
        if( Authority.Scheme != "https" ) context.Error( $"'{context.Path}:Authority': https expected." );
    }
}

/// <summary>
/// An opaque section (the shape of the frontier of a Cris client: a string, a list or an object).
/// </summary>
public sealed class OpaqueModel : IConfigurationModel
{
    public ImmutableConfigurationSection? Frontier { get; init; }
}

/// <summary>
/// The root model of the tests.
/// </summary>
public sealed class RootModel : IConfigurationModel
{
    [Run]
    public int Count { get; init; } = 3;

    public Mode Mode { get; init; }

    public IReadOnlyList<string> Cultures { get; init; } = [];

    public PasskeyModel? Passkey { get; init; }

    public IReadOnlyDictionary<string, SchemeModel> Schemes { get; init; } = new Dictionary<string, SchemeModel>();

    public IReadOnlyDictionary<string, TimeSpan> Lifetimes { get; init; } = new Dictionary<string, TimeSpan>();

    [ConfigurationPerDeployment]
    public string? PublicUrl { get; init; }

    [ConfigurationSchema( "https://json.schemastore.org/appsettings.json#/definitions/kestrel" )]
    public IConfiguration? Kestrel { get; init; }

    [ConfigurationDevDefault( "Server=.;Database={Domain}_{AppContext};Integrated Security=True" )]
    public ConfigurationSecretValue? ConnectionString { get; init; }

    public IReadOnlyDictionary<string, ConfigurationSecretValue> Databases { get; init; } = new Dictionary<string, ConfigurationSecretValue>();
}

/// <summary>
/// A model that others than its reader create (a configurable real object: <c>new</c> without its values): its required
/// keys are declared by the attribute, not by the C# keyword.
/// </summary>
public sealed class CreatedByOthersModel : IConfigurationModel
{
    [ConfigurationRequired]
    public ConfigurationSecretValue ConnectionString { get; init; }

    [ConfigurationRequired]
    public string Name { get; init; } = "";

    public bool Flag { get; init; }
}

/// <summary>
/// A property type that is not supported.
/// </summary>
public sealed class UnsupportedModel : IConfigurationModel
{
    public System.IO.Stream? Stream { get; init; }
}

/// <summary>
/// A model with Compile values (the build sees them only), a required Init value and a nested model.
/// </summary>
public sealed class BuildModel : IConfigurationModel
{
    [Compile]
    public string? RequestPath { get; init; }

    [Compile]
    public IReadOnlyList<string> Cultures { get; init; } = [];

    public required string Address { get; init; }

    [Run]
    public int Count { get; set; } = 3;

    public NestedBuildModel? Nested { get; init; }

    public void Validate( IConfigurationValidationContext context )
    {
        if( Address == null ) context.Error( $"'{context.Path}:Address' is null." );
    }
}

/// <summary>
/// A nested model with a Compile value and an Init one.
/// </summary>
public sealed class NestedBuildModel : IConfigurationModel
{
    [Compile]
    public int Port { get; init; } = 80;

    public string Name { get; init; } = "default";
}

/// <summary>
/// A configurable type whose configuration is its model, designated by its constructor.
/// </summary>
public sealed class OwnerWithModel
{
    public OwnerWithModel( BuildModel configuration, IServiceProvider services ) { }
}

/// <summary>
/// A type that is not a model and declares a level on a property: an error.
/// </summary>
public sealed class OwnerWithProperties
{
    [Run]
    public int ParallelRunnerCount { get; set; } = 1;
}

/// <summary>
/// A type that takes a model and declares a level on a property: an error.
/// </summary>
public sealed class OwnerWithBoth
{
    public OwnerWithBoth( BuildModel configuration ) { }

    [Run]
    public int ParallelRunnerCount { get; set; } = 1;
}

/// <summary>
/// A configurable type with two models: an error.
/// </summary>
public sealed class OwnerWithTwoModels
{
    public OwnerWithTwoModels( BuildModel a, PasskeyModel b ) { }
}

/// <summary>
/// A configurable type with two public constructors, one with its model: an error.
/// </summary>
public sealed class OwnerWithTwoConstructors
{
    public OwnerWithTwoConstructors() { }

    public OwnerWithTwoConstructors( BuildModel configuration ) { }
}

/// <summary>
/// A real object that is its own model.
/// </summary>
public class RealObjectModel : IRealObject, IConfigurationModel
{
    [Compile]
    public string Server { get; init; } = "localhost";
}

/// <summary>
/// A real object that is not a model and takes a model: an error.
/// </summary>
public class RealObjectWithModel : IRealObject
{
    public RealObjectWithModel( BuildModel configuration ) { }
}

/// <summary>
/// A real object that is not a model and declares a level on a property: an error.
/// </summary>
public class RealObjectWithProperties : IRealObject
{
    [Run]
    public int Count { get; set; }
}

/// <summary>
/// A class that is not a model: it doesn't implement IConfigurationModel.
/// </summary>
public sealed class NotAModel
{
    public string? Name { get; init; }
}

/// <summary>
/// A model that can be specialized: its Validate is virtual.
/// </summary>
public class BaseModel : IConfigurationModel
{
    /// <summary>
    /// Gets the name.
    /// </summary>
    public string Name { get; init; } = "base";

    [Compile]
    public int Level { get; init; } = 1;

    public virtual void Validate( IConfigurationValidationContext context )
    {
        if( Name.Length == 0 ) context.Error( $"'{context.Path}:Name' is empty." );
    }
}

/// <summary>
/// A specialized model: it has the properties of its base, its Validate calls the base one.
/// </summary>
public sealed class DerivedModel : BaseModel
{
    public int Extra { get; init; } = 2;

    public override void Validate( IConfigurationValidationContext context )
    {
        base.Validate( context );
        if( Extra < 0 ) context.Error( $"'{context.Path}:Extra' is negative." );
    }
}

/// <summary>
/// A security setting read on the party only (<see cref="DefaultsMode.None"/>) next to a regular one.
/// </summary>
[ConfigurationModel( Defaults = DefaultsMode.None )]
public sealed class AnchorsModel : IConfigurationModel
{
    public IReadOnlyDictionary<string, string>? Anchors { get; init; }

    [ConfigurationDefaults( DefaultsMode.MergeKeyByKey )]
    public int Days { get; init; } = 30;
}

/// <summary>
/// A model with run values: its own, and the ones of a nested model.
/// </summary>
public sealed class RunModel : IConfigurationModel
{
    [Run]
    public int RunnerCount { get; set; } = 1;

    public string Name { get; init; } = "default";

    public RunOptionsModel Options { get; init; } = new RunOptionsModel();
}

public sealed class RunOptionsModel : IConfigurationModel
{
    [Run]
    public TimeSpan Delay { get; set; }

    [Run]
    public string? Label { get; set; }

    [Compile]
    public int Port { get; init; } = 80;
}

/// <summary>
/// Invalid run values: not a basic value, an init setter, a nullable value type, a secret.
/// </summary>
public sealed class BadRunModel : IConfigurationModel
{
    [Run]
    public RunOptionsModel Nested { get; set; } = new RunOptionsModel();

    [Run]
    public int InitOnly { get; init; }

    [Run]
    public int? Nullable { get; set; }

    [Run]
    public ConfigurationSecretValue? Secret { get; set; }

    [Run]
    public IReadOnlyList<string> List { get; set; } = [];
}

/// <summary>
/// A run value in a list of models: its path is not fixed.
/// </summary>
public sealed class RunInListModel : IConfigurationModel
{
    public IReadOnlyList<RunOptionsModel> Items { get; init; } = [];
}

/// <summary>
/// A run value whose setter validates: the same code handles the configured value and a change while the application
/// runs.
/// </summary>
public sealed class ValidatingSetterModel : IConfigurationModel
{
    int _count = 1;

    [Run]
    public int Count
    {
        get => _count;
        set
        {
            if( value < 1 ) throw new ArgumentOutOfRangeException( nameof( value ), "Count must be positive." );
            _count = value;
        }
    }
}

/// <summary>
/// A local party (the shape of LocalPartyConfiguration): a public URL read on the party only, and the slots of its
/// features.
/// </summary>
public sealed class PartyModel : IConfigurationModel
{
    [ConfigurationDefaults( DefaultsMode.None )]
    public Uri? PublicUrl { get; init; }

    public string? DefaultAssembly { get; init; }

    /// <summary>
    /// Gets the features of the party.
    /// </summary>
    [ConfigurationSectionKinds( "Party", "Local" )]
    public ConfigurationSlots Features { get; init; } = ConfigurationSlots.Empty;
}

/// <summary>
/// A feature of a party (the shape of the HttpEndpoint feature): read from a slot, with the "Defaults" above the party.
/// </summary>
public sealed class EndpointModel : IConfigurationModel
{
    public string[] Urls { get; init; } = [];

    public bool Thing { get; init; }

    public int Port { get; init; } = 80;

    public PasskeyModel? Passkey { get; init; }
}

/// <summary>
/// A singleton that has a party: its "Local" may be absent.
/// </summary>
public sealed class HostModel : IConfigurationModel
{
    public string? Name { get; init; }

    public PartyModel? Local { get; init; }

    public EndpointModel? Endpoint { get; init; }
}

/// <summary>
/// [ConfigurationSectionKinds] on a property that is not a ConfigurationSlots.
/// </summary>
public sealed class BadSlotsTypeModel : IConfigurationModel
{
    [ConfigurationSectionKinds( "Local" )]
    public IReadOnlyDictionary<string, IConfigurationSection>? Features { get; init; }
}

/// <summary>
/// A ConfigurationSlots without [ConfigurationSectionKinds].
/// </summary>
public sealed class UndeclaredSlotsModel : IConfigurationModel
{
    public ConfigurationSlots Features { get; init; } = ConfigurationSlots.Empty;
}

/// <summary>
/// Two slots properties.
/// </summary>
public sealed class TwoSlotsModel : IConfigurationModel
{
    [ConfigurationSectionKinds( "Local" )]
    public ConfigurationSlots A { get; init; } = ConfigurationSlots.Empty;

    [ConfigurationSectionKinds( "Remote" )]
    public ConfigurationSlots B { get; init; } = ConfigurationSlots.Empty;
}

/// <summary>
/// A property named "Defaults": a reserved key.
/// </summary>
public sealed class DefaultsKeyModel : IConfigurationModel
{
    public string? Defaults { get; init; }
}

/// <summary>
/// The clients of a party (the shape of the "PartyClient" feature): its entries, read on its own section only.
/// </summary>
public sealed class ClientsModel : IConfigurationModel
{
    /// <summary>
    /// Gets the clients, by name.
    /// </summary>
    [ConfigurationEntries, ConfigurationDefaults( DefaultsMode.None )]
    public IReadOnlyDictionary<string, ClientModel> Clients { get; init; } = new Dictionary<string, ClientModel>();
}

/// <summary>
/// A client: its types and the slots of its client features.
/// </summary>
public sealed class ClientModel : IConfigurationModel
{
    public string[]? Types { get; init; }

    [ConfigurationSectionKinds( "Client" )]
    public ConfigurationSlots Features { get; init; } = ConfigurationSlots.Empty;
}

/// <summary>
/// Described keys and entries that the "Defaults" above complete (entry by entry, as a dictionary of models).
/// </summary>
public sealed class CatalogModel : IConfigurationModel
{
    public string? Title { get; init; }

    [ConfigurationEntries]
    public IReadOnlyDictionary<string, ItemModel> Items { get; init; } = new Dictionary<string, ItemModel>();
}

/// <summary>
/// An entry of the <see cref="CatalogModel"/>.
/// </summary>
public sealed class ItemModel : IConfigurationModel
{
    public int Count { get; init; }

    public string? Name { get; init; }

    public ConfigurationSecretValue? Key { get; init; }
}

/// <summary>
/// [ConfigurationEntries] on a dictionary of values.
/// </summary>
public sealed class BadEntriesTypeModel : IConfigurationModel
{
    [ConfigurationEntries]
    public IReadOnlyDictionary<string, string>? Values { get; init; }
}

/// <summary>
/// Entries and slots.
/// </summary>
public sealed class EntriesAndSlotsModel : IConfigurationModel
{
    [ConfigurationEntries]
    public IReadOnlyDictionary<string, ItemModel>? Items { get; init; }

    [ConfigurationSectionKinds( "Local" )]
    public ConfigurationSlots Features { get; init; } = ConfigurationSlots.Empty;
}

/// <summary>
/// Two entries properties.
/// </summary>
public sealed class TwoEntriesModel : IConfigurationModel
{
    [ConfigurationEntries]
    public IReadOnlyDictionary<string, ItemModel>? A { get; init; }

    [ConfigurationEntries]
    public IReadOnlyDictionary<string, ItemModel>? B { get; init; }
}

/// <summary>
/// The shape of ObjectMixer's model: its "Assemblies" is a nested model that a "Defaults" may seal.
/// </summary>
public sealed class MixerModel : IConfigurationModel
{
    public AssembliesModel? Assemblies { get; init; }

    public IReadOnlyDictionary<string, string> Names { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// The assemblies of <see cref="MixerModel"/>.
/// </summary>
public sealed class AssembliesModel : IConfigurationModel
{
    public string? Default { get; init; }

    public IReadOnlyDictionary<string, string> Aliases { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// A property named "SealedSection": a reserved key.
/// </summary>
public sealed class SealedSectionKeyModel : IConfigurationModel
{
    public bool SealedSection { get; init; }
}

/// <summary>
/// Lists of type names (<see cref="ConfigurationTypeNamesAttribute"/>) and a list of values.
/// </summary>
public sealed class TypeNamesModel : IConfigurationModel
{
    [ConfigurationTypeNames]
    public IReadOnlyList<string> Types { get; init; } = [];

    [ConfigurationTypeNames]
    public IReadOnlyList<string>? ExcludedTypes { get; init; }

    public IReadOnlyList<string> Cultures { get; init; } = [];
}

/// <summary>
/// A [ConfigurationTypeNames] that is not on a list of strings.
/// </summary>
public sealed class BadTypeNamesModel : IConfigurationModel
{
    [ConfigurationTypeNames]
    public IReadOnlyList<int> Numbers { get; init; } = [];
}

/// <summary>
/// A model with a structured
/// documentation.<para>Its second
/// paragraph.</para>
/// </summary>
public sealed class DocumentedModel : IConfigurationModel
{
    /// <summary>
    /// The mode. It is one of:
    /// <list type="bullet">
    ///   <item>A plain <c>item</c>.</item>
    ///   <item><term>Off</term><description>Nothing, see
    ///   <see cref="Steps"/>.</description></item>
    ///   <item><term>Alone</term></item>
    ///   <item><description><para>One.</para><para>Two.</para>
    ///     <list type="number"><item>First.</item><item>Second.</item></list>
    ///   </description></item>
    ///   <item></item>
    /// </list>
    /// After the list.
    /// <para></para>
    /// </summary>
    public string? Mode { get; init; }

    /// <summary>
    /// <list type="number"><item>Do this<br/>then that.</item><item>Done.</item></list>
    /// </summary>
    public string? Steps { get; init; }
}

/// <summary>
/// A model with values that the build writes.
/// </summary>
public sealed class BuildOutputModel : IConfigurationModel
{
    [Compile]
    public string? Source { get; init; }

    [Compile]
    [ConfigurationBuildOutput]
    public string? Computed { get; init; }

    [Compile]
    [ConfigurationBuildOutput]
    public IReadOnlyDictionary<string, string> Facts { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Invalid: the build writes Compile values only.
/// </summary>
public sealed class InvalidBuildOutputModel : IConfigurationModel
{
    [ConfigurationBuildOutput]
    public string? Computed { get; init; }
}
