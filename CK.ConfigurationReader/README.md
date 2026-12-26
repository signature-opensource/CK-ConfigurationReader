# CK.ConfigurationReader

A configurable type (a configurable singleton or real object, a party feature, a client feature, an option) has a
configuration section. Read by
hand, its keys are declared nowhere: the tools can't show them, type them or tell a misspelled one, and every owner
writes its own reader. This package makes the section a **model**: a class whose properties are the keys, read and
validated for its owner, and described for the tools (the App builder, the configurator) as a JSON Schema.

## A model

```csharp
public sealed class PasskeyConfiguration : IConfigurationModel
{
    /// <summary>Gets the relying party identifier: a domain name.</summary>
    public required string RpId { get; init; }

    public string? RpName { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes( 5 );

    // A derived member (a normalized value, a computed default): not a key.
    public string EffectiveRpName => RpName ?? RpId.ToLowerInvariant();

    public void Validate( IConfigurationValidationContext context )
    {
        if( Timeout <= TimeSpan.Zero || Timeout > TimeSpan.FromMinutes( 10 ) ) context.Error( $"'{context.Path}:Timeout': at most 10 minutes." );
    }
}
```

- [`IConfigurationModel`](https://github.com/signature-opensource/CK-Abstractions/blob/stable/CK.Abstractions/ConfigurationModel/IConfigurationModel.cs)
  marks the class: a model is a concrete class that implements it (`ConfigurationOwner.IsModel`), with a parameterless
  constructor (public or not). The configurable type that owns it takes it as a parameter of its constructor, or is the
  model itself (see [The configuration of a type](#the-configuration-of-a-type)).
- **The keys** are the public instance properties with a setter or an `init` accessor, declared by the class or inherited
  from its base classes: a `required` one is required, a nullable one is optional, an initializer is the default. A
  model that others than its reader create (a configurable real object: the engine creates it, then it receives its
  values) can't use `required` (the C# rule wants the code that writes `new` to set it): its property is
  `[ConfigurationRequired]`, which says the same to the reader. A get-only property is a derived member.
- **A property** is a basic value (string, bool, int, long, double, decimal, an enum by name, `TimeSpan`, `Guid`, `Uri`),
  a nested model, a list (an array, `IReadOnlyList<T>`, `IReadOnlyCollection<T>`, `IEnumerable<T>`) of values or models,
  a dictionary by name of models or of values (`IReadOnlyDictionary<string, T>`, `IDictionary`, `Dictionary`), or an opaque
  section typed `IConfiguration`, `IConfigurationSection` or `ImmutableConfigurationSection` (its value is the
  `ImmutableConfigurationSection` read; its consumer reads it; `[ConfigurationSchema( uri )]` names the JSON Schema that
  describes it).
- **The slots** (see [The slots](#the-slots)): one `ConfigurationSlots` property decorated with `[ConfigurationSectionKinds( kinds )]`
  receives the keys that the model doesn't describe.
- **The entries** (see [The entries](#the-entries)): one `IReadOnlyDictionary<string, TModel>` property decorated with
  `[ConfigurationEntries]` receives them instead, each one read as a `TModel` (a model has slots or entries).
- **`"Defaults"` and `"SealedSection"` are reserved** at any level: no property can be named so (see
  [The "Defaults"](#the-defaults) and [The sealed sections](#the-sealed-sections)).
- **The metadata** are attributes of the properties (CK.Abstractions): the level, `[Compile]`, `[Init]` (the
  default) or `[Run]`, then `[ConfigurationPerDeployment]` (each deployment writes the value).
  `GetSecretPaths()` and `GetPerDeploymentPaths()` of a description give their paths in the section of the model
  (`"Schemes:*:ClientSecret"`): the App builder declares them wherever the model is read. `GetSecrets()` adds whether
  a secret may be missing (a nullable property: the builder writes an optional handle) and the template of its
  development default (`[ConfigurationDevDefault]`, `DevDefault` of the property, for the tools only).
  `[ConfigurationTypeNames]` on a list of strings says that it holds type names (`IsTypeNames`): written as a string, it
  is one entry, never split on its commas (`"*, Acme"`); its JSON Schema marks the items (`x-ck-format: "typeName"`).
- **`[ConfigurationBuildOutput]`** marks a `[Compile]` property that the build writes (an engine burns its value in the
  section), never the configuration (`IsBuildOutput`): the Compile view refuses a written one at any level, the run time
  reads it like any other value. Its JSON Schema is `readOnly` with `x-ck-buildOutput`, the Markdown table ignores it.
- **A secret** is a property of type `ConfigurationSecretValue` (CK.Abstractions): the type says it, without an
  attribute. Read before the handles are resolved (the build reads the configuration files), it is a value or the name
  of the secret of its handle (`{ "$SECRET": "<Name>" }` or the optional `{ "$SECRET?": "<Name>" }`, with its optional
  development default `"$DEV_DEFAULT"`) that its consumer resolves or projects. At run time the handles are resolved: it
  is a value. The model knows whether a handle is optional and whether it has a development default
  (`IsOptional`, `HasDevDefault`), never the value of the default: it is applied where the configuration is resolved,
  in development only. The markdown of a model says it the same way.
- `IConfigurationModel.Validate( IConfigurationValidationContext )` (optional: it does nothing by default; the `Path` of
  the section, `Error`, `Warn`) checks what the types can't say. It has no service: it runs wherever the model is read. A
  model that can be specialized declares it `public virtual`, and an override calls the base one.

## The description

[`ConfigurationModelDescription`](ConfigurationModelDescription.cs) describes a model: its properties, their kind, types,
required, nullable, default value, metadata and the summary of their Xml documentation.

- **By reflection**, for the tools, the App builder, the engines and the tests:
  [`ConfigurationModelDescription.TryGet( Type )`](ConfigurationModelDescription.cs) builds it once per type, or says why
  the type is not a model (not a concrete class that implements `IConfigurationModel`, an unsupported property type, no
  parameterless constructor, a property that hides an inherited one).
  The documentation comes from the Xml documentation file next to the model's assembly, when there is one (the packages
  have it; a local Debug build doesn't). It is a text: the paragraphs (`<para>`) and the lists (`<list>`) of the summary are
  separated by an empty line, an item is a line that starts with `- ` (`- term: description`) or `1. ` in a numbered
  list. Its first paragraph should say what the value is: a tool can show it alone (the form of the configurator does).
- **As code**, at run time: the engine that creates a modeled object generates its description and its creation with
  [CK.ConfigurationReader.Engine](../CK.ConfigurationReader.Engine/README.md). The model is created without reflection: an
  `[UnsafeAccessor]` calls its constructor and the `init` setters of the read properties, on the class that declares them
  (the others keep their initializer). The `required` (and `[ConfigurationRequired]`) members are checked by the
  reader, never by a constructor.

A project that declares a model needs nothing but this package (no analyzer, no `partial`).

## Reading a model

[`ConfigurationModelReader.TryRead`](ConfigurationModelReader.cs) reads a model, by its description (`TryRead<T>`
describes `T` by reflection: the tools and the tests), from the **layers** of its section: the section itself, then the
sections that hold its defaults, the nearest first. The layers are given, or found from an **anchor** (see
[The "Defaults"](#the-defaults)).

- **Key by key:** each property is the value of the nearest layer that has its key; a nested model key by key from the
  layers of its key; a dictionary entry by entry (the union of the entries of the layers: a model key by key, a value
  from the nearest layer; the `"Defaults"` of a dictionary of models is not an entry: it holds the defaults of the
  entries, pulled by the readers anchored on an entry); a list as a whole. A list of
  values also accepts a comma separated string.
- **The section of a model may be true or false:** `true` is the model with its defaults (an empty section: the layers
  above still complete it); `false` is no entry (an entry, of `[ConfigurationEntries]` or of a dictionary of models: it
  removes an entry of a layer above) or the default of a nested model (its initializer). Any other value where a model
  is expected (`"App": 3`) is a problem: no entry, the default of a nested model. The nearest `true` or `false` is
  accessed. An empty value is an empty section (the .NET configuration represents `{}` by an empty
  value).
- **The reserved keys** (the options of the owner of the model, keys of the same section) are not unknown keys.
- **The own section only is checked:** an unknown key of the section is a problem; a key of a layer above (a
  `"Defaults"`) that nobody reads is found by the access tracker, once, at the end of the readings.
- **Every error is collected** in the `UserMessageCollector` (CK.Globalization): an unknown key of the section, a missing
  required key, a value that can't be converted (the invariant culture: `"00:05:00"`, `"1.00:00:00"` for a `TimeSpan`),
  then `Validate` of every model (the root, a nested model, an item of a list, an entry of a dictionary), once its keys
  are read without error.
- **Fail closed:** when an error has been collected, there is no model.
- **The Compile view** (`compileView: true`, or `ConfigurationModelReader.TryReadCompileView<T>`) is what the build sees:
  only the `[Compile]` properties are read (and the content of a `[Compile]` property); the others keep their default, a
  missing required one is not an error. A nested model is entered for its own `[Compile]` values; a list or a dictionary
  is read as a whole when it is `[Compile]`. An unknown key is still a problem. The view is not validated: `Validate`
  would see the defaults of the other values, so the model is validated where it is read whole.

Outside DI (at build time, in a tool), a collector is
`new UserMessageCollector( new CurrentCultureInfo( new TranslationService(), culture ) )`.

## The slots

A model that owns components (a party and its features, a client and its client features) declares its **slots**:

```csharp
[ConfigurationModel( Defaults = DefaultsMode.None )]
public sealed class LocalPartyConfiguration : IConfigurationModel
{
    public string? PublicUrl { get; init; }

    [ConfigurationSectionKinds( "Party", "Local" )]
    public ConfigurationSlots Features { get; init; } = ConfigurationSlots.Empty;
}
```

- The reader puts in the [`ConfigurationSlots`](ConfigurationSlots.cs) the keys of the model's own section that the model
  doesn't describe (not `"Defaults"`, not `"SealedSection"`, not the reserved keys): they are not unknown keys. A slot is `true`, `false` or a
  section. The slots property is no key (`Find` doesn't return it); a model has at most one.
- The model doesn't read its slots: its **owner** does, with the model of the configurable type whose parent section
  kind and section key (`IConfigurableTypeAttribute.ParentSectionKind`, `SectionKey`, CK.Abstractions) fill the slot. `ConfigurationSlots.Owner` is the
  model's own section: the anchor of these readings, so that a slot finds its `"Defaults"`.
- A nested model that has slots is read even when its section is missing (`"AppIdentity"` without `"Local"`): its
  `Owner` is the missing section, with its lookup parents, so a party without keys still pulls its features from the
  `"Defaults"` above it. A nested model without slots and without section keeps its initializer.
- The section kinds are declared (`ConfigurationPropertyDescription.SectionKinds`): any reader can check a slot key
  against the configurable types of the set, without knowing the owner.

## The entries

A section whose keys are names, each one an instance of the same model (the clients of a party:
`"PartyClient": { "App": { ... }, "MiniApp": { ... } }`), is read by a model that declares its **entries**:

```csharp
[ConfigurationModel( Defaults = DefaultsMode.None )]
public sealed class PartyClientConfiguration : IConfigurationModel
{
    [ConfigurationEntries]
    public IReadOnlyDictionary<string, ClientConfiguration> Clients { get; init; } = ...;
}
```

- The reader reads each key of the section that the model doesn't describe as an entry model (its other properties stay
  its described keys). The entries property is no key (`Find` doesn't return it, `ConfigurationModelDescription.Entries`
  does); a model has at most one, and no slots with it.
- The entries are read as a dictionary of models: the union of the entries of the layers, each entry key by key. With
  `DefaultsMode.None`, they are read on the own section only: an entry in a `"Defaults"` above is an error.
- An entry model can have slots: their `Owner` is the entry's own section.
- In the JSON Schema, the model's `additionalProperties` is the entry model and `x-ck-entries` is `true`; the paths of
  the secrets and of the values per deployment of an entry start with `*` (`GetSecretPaths()`: `"*:ClientSecret"`).

## The "Defaults"

`"Defaults"` is a reserved key at any level: a bag of values that the sections below it pull, to avoid repeating them.
It is not modeled: a value is looked up where a section is read.

- **The anchor:** `TryRead( description, anchor, path, collector, allowDefaults: true )` reads the section `anchor:path`,
  then the `path` in the `"Defaults"` of each ancestor of the anchor, the nearest first
  ([`GetSectionAndDefaults`](ConfigurationModelReader.cs)). The party `"AppIdentity:Local"` reads its feature `"HttpEndpoint"` and
  finds `"AppIdentity:Defaults:HttpEndpoint:Urls"`. The `"Defaults"` of the anchor itself holds the defaults of the
  sections below it, not of the anchor's own keys.
- **The rules are the reader's:** a value is the nearest one, a list is taken whole from the nearest layer
  (`"Urls": ["c"]` on the party hides `"Urls": ["a", "b"]` of the `"Defaults"`), a nested model and a dictionary are read
  key by key.
- **A model chooses its mode** (`[ConfigurationModel( Defaults = ... )]`), and a property that differs from its model too
  (`[ConfigurationDefaults( ... )]`): `DefaultsMode.MergeKeyByKey` (the default), `DefaultsMode.Nearest` (the nearest
  level that has the section gives all of it, the farther ones don't complete it) or `DefaultsMode.None` (the own section
  only: a value in a `"Defaults"` is an error).
- **A raw value:** `ReadKey( anchor, path, allowDefaults )` returns the value and the path where it has been found.
- **The accesses:** a [`ConfigurationAccessTracker`](ConfigurationAccessTracker.cs) given to the readings (below an
  anchor or along explicit layers) records the sections the values are taken from (a list taken whole: its items; a value hidden by a nearer one is not accessed). At
  the end of the readings, `GetUnaccessedDefaults( root )` gives the values of the `"Defaults"` (at any level) that
  nobody read, once: a misspelled key, a component that nobody pulls, a value that every section overrides. Their owner
  reports them (the reader reports the unknown keys of the own section only).

## The effective section

[`ConfigurationEffectiveSection.Get`](ConfigurationEffectiveSection.cs) gives the keys and the values that the reader takes
from the layers as one section, at the path of the own section, whatever the layer that has each value: a tool that shows
or analyzes a section (the CKonf plugins of the configurator) sees what the application reads. The rules are the
reader's. A key that the model doesn't describe is an option of its owner, combined by its structure (an object key by
key, a list as a whole), or a slot (of the own section only). Nothing is checked: the reading of the model reports the
errors.

## The sealed sections

`"SealedSection": true` seals a section of a `"Defaults"`: a nearer level can't redefine it. A section or a value at the
same path in a nearer level (the own section, a nearer `"Defaults"`) is an error, a value included (below a sealed
`"HttpEndpoint"`, `"HttpEndpoint": false` is an error: the declaration is final, its activation included); the farther
levels still combine with it. Its target: what a `"Defaults"` seals, a dynamic party (the instance of an opened
template, a tenant created at run time) can't change. Only a section of a `"Defaults"` can be sealed: anywhere else
(the own section, where nothing is nearer) `"SealedSection"` seals nothing and is an error, whatever its value; on the
`"Defaults"` itself too (a bag of values, not a section that a level reads).

```json
"Defaults": {
  "ObjectMixer": { "Assemblies": { "Default": "Acme.Mixers", "SealedSection": true } }
}
```

- **One rule, checked by the reader** ([`CheckSealedSections`](ConfigurationModelReader.cs)): every reading checks the
  levels of every section it reads (the model, its nested models, its dictionaries, lists, opaque sections and entries);
  `GetSectionAndDefaults` with a collector checks the path and each of its prefixes (a hand reader of
  `"HttpEndpoint:InProcess"` sees the seal of `"HttpEndpoint"`). A hand reader that uses `GetSection` alone doesn't check
  it.
- **A reserved key** at any level, like `"Defaults"` (`ConfigurationModelReader.SealedSectionKey`, `IsReservedKey`): no
  model property, slot or dictionary entry has this name; a value that is not a boolean is an error; the JSON Schema
  accepts `"SealedSection": boolean` in every object (`x-ck-sealedSection`); the reader accesses it (never reported as an
  unread value of a `"Defaults"`).
- It is not the `"$LOCK"` of a configuration file (a build directive that restricts the values to a level, removed before
  any reading).

## The configuration of a type

A configurable type has one configuration: a model.
[`ConfigurationOwner.TryGet`](ConfigurationOwner.cs) finds it, for the engines, the App builder and the tools alike:

- **a model is its own model:** a type that is a configuration model is configured by its own properties (the keys of
  its section). A configurable real object and a configurable singleton are their own model;
- **its model** is designated by its construction: the parameter of its public constructor whose type is a configuration
  model (at most one, and then the type has one public constructor);
- **a level** (`[Compile]`, `[Init]`, `[Run]`) is declared on a property of a model only: on a property of a type that
  is not a model, it is an error;
- **a real object** (`IRealObject`) is configurable only as its own model: a real object that is not a model and has a
  model parameter is an error.

## The run values

A `[Run]` property is a value that its code can change while the application runs.
[`ConfigurationRunValue.TryCollect`](ConfigurationRunValue.cs) finds the run values of a model and checks their rules,
for the App builder (it declares them: a `"$LOCK"` can restrict them) and for the engine of the dynamic configuration
(it generates their accessors):

- **a basic value:** a number, a boolean, a string, an enum, a `TimeSpan` or a `Guid`
  (`ConfigurationRunValue.IsRunValueType`). `[Run]` on a nested model, a list, a dictionary, a secret or a nullable
  value type is an error;
- **a public `set`** (not an `init`): its value changes after the construction. The setter may validate (it handles a
  change while the application runs too): a setter that throws is an error of the reading (`Invalid configuration of
  'path': message`), a model's `Validate` is for the rules between its values;
- **a fixed path** (`ConfigurationRunValue.Path`, relative to the section of the model: `"Options:Delay"`): a nested
  model is entered for its own run values, a model in a list or in a dictionary can't have one.

## The JSON Schema

[`ConfigurationModelSchema.ToJsonSchema`](ConfigurationModelSchema.cs) writes a description as a JSON Schema (2020-12):
an object per model, of type `["object", "boolean"]` (its section may be `true` or `false`) (`required`,
`additionalProperties: false`, `description`; a model with slots accepts any other key,
`true`, `false` or an object, and lists its kinds in `x-ck-slots`; a model whose section has sections below it accepts a
`"Defaults"` object, `x-ck-defaults`; every object accepts `"SealedSection": boolean`), the nested models in `$defs`, the lists
as arrays (a list of values also accepts a string), the dictionaries as objects of models or of values
(`additionalProperties`), an opaque property as a
`$ref` to its schema, the default value of a basic value as its `default`. The CK vocabulary (annotations): `x-ck-level` (when not `Init`), `x-ck-secret`, `x-ck-devDefault` (the template of a development default),
`x-ck-perDeployment`, `x-ck-buildOutput` (with the standard `readOnly`), `x-ck-format` (`"timespan"` on a `TimeSpan` string: the .NET syntax `"00:05:00"`, not the ISO 8601
`duration` of JSON Schema).

## The Markdown table

[`ConfigurationModelMarkdown.AppendTable`](ConfigurationModelMarkdown.cs) writes a model instance as a Markdown table,
one row per property: its value, `*(default)*` when the configuration doesn't write the key (the written keys are
given), `*(secret)*` for a secret (its value is never written), the keys of the slots (a disabled one marked `(off)`), the
names of the entries. A nested model is written as JSON (never when it holds a secret), its slots as the array of their
keys. An opaque section is written as the JSON of its content (its values are strings, children named `0`, `1`... are an
array). It reads the instance by reflection: it is for the tools and the App builder (the `architecture.md` of a host), not
for the run time.
