# OKF4net.Catalog.EmbeddedResources

Declares a bundle embedded in one of your assemblies as a source of an
[`OKF4net.Catalog`](https://github.com/jchable/okf4net/blob/main/src/OKF4net.Catalog/README.md)
knowledge catalog, so that it is searched with your other sources. It is a thin
factory over
[`OKF4net.Providers.EmbeddedResources`](https://github.com/jchable/okf4net/blob/main/src/OKF4net.Providers.EmbeddedResources/README.md),
kept in its own package so that shipping a bundle inside an assembly does not
bring the catalog with it. No third-party dependency.

```sh
dotnet add package OKF4net.Catalog.EmbeddedResources
```

The project that declares the `<OkfBundle>` item needs its own direct
`PackageReference` to `OKF4net.Providers.EmbeddedResources`: that package's
build step does not flow through another package's reference.

```csharp
using OKF4net.Catalog;
using OKF4net.Catalog.EmbeddedResources;

var catalog = new FileKnowledgeCatalog(new KnowledgeCatalogOptions
{
    CatalogFilePath = "knowledge/catalog.json",
    CatalogRoot = "knowledge",
    ProviderFactories = [new EmbeddedBundleProviderFactory(typeof(Program).Assembly)],
});
```

```json
{
  "version": 1,
  "sources": [
    { "id": "handbook", "provider": "embedded", "settings": { "prefix": "handbook" } }
  ]
}
```

With `OKF4net.Catalog.Hosting`, register the factory with `AddProviderFactory`
inside `AddKnowledge`.

| Setting | Required | Meaning |
|---|---|---|
| `prefix` | yes | The `Prefix` of the `OkfBundle` item. |
| `assembly` | when several assemblies are handed over | An assembly's simple name. |

The manifest chooses among the assemblies **your code handed over**. It never
names one to load: what code a process loads is not configuration, and loading
by name does not survive trimming or Native AOT. With several assemblies,
`assembly` is required even when only one of them has the prefix, so that adding
an assembly never changes what a manifest means.

## When something is wrong

A missing `prefix`, an unknown assembly or a prefix under which the assembly
holds nothing is reported as `ProviderUnavailable`, and rejects the **whole
load**, not that source alone: at start-up the catalog throws a
`CatalogException`, and at a reload it keeps the previous snapshot. The
diagnostic names the exception's type only; check the source's settings against
`EmbeddedResourceBundleProvider.GetBundlePrefixes(assembly)`. Any other setting
is rejected as `IllegalSetting`.

## Licence

LGPL-3.0-or-later.
