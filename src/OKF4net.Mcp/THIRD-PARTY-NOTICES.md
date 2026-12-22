# Third-party notices for okf-mcp

`okf-mcp` is a .NET tool, so its package carries its dependencies. The OKF4net
assemblies in it are LGPL-3.0-or-later (see `NOTICE`). **Every package listed
below is the work of others, redistributed unmodified, under its own licence.**
The licence column is the SPDX expression each package declares; the linked
files, in `third-party-licenses/`, hold the licence texts, copyright lines and
notices.

Where the texts come from:

- `dotnet-THIRD-PARTY-NOTICES*.txt`, `machinelearning-LICENSE.txt` and
  `machinelearning-THIRD-PARTY-NOTICES.txt` are copied from the NuGet packages
  themselves.
- The other packages carry no licence file. `dotnet-LICENSE.txt`,
  `dotnet-extensions-LICENSE.txt`, `mcp-csharp-sdk-*` and `protobuf-LICENSE.txt`
  are copied from each project's repository, at a source commit one of its
  packages declares.
- `agent-framework-LICENSE.txt` and `aws-sdk-net-*` are copied from the default
  branch of each repository on 2026-11-30: those packages declare no source
  commit.

The test `OkfMcpThirdPartyNoticesTests` fails when this table no longer matches
the packages restored for `okf-mcp`, when a declared licence changes, or when a
licence or notice file a package carries is no longer reproduced here. It cannot
see a change in a text a package does not carry.

| Package | Licence | Texts |
|---|---|---|
| `AWSSDK.Core` | Apache-2.0 | [aws-sdk-net-License.txt](third-party-licenses/aws-sdk-net-License.txt), [aws-sdk-net-Notice.txt](third-party-licenses/aws-sdk-net-Notice.txt) |
| `AWSSDK.Extensions.Numerics` | Apache-2.0 | [aws-sdk-net-License.txt](third-party-licenses/aws-sdk-net-License.txt), [aws-sdk-net-Notice.txt](third-party-licenses/aws-sdk-net-Notice.txt) |
| `AWSSDK.S3` | Apache-2.0 | [aws-sdk-net-License.txt](third-party-licenses/aws-sdk-net-License.txt), [aws-sdk-net-Notice.txt](third-party-licenses/aws-sdk-net-Notice.txt) |
| `AWSSDK.SecurityToken` | Apache-2.0 | [aws-sdk-net-License.txt](third-party-licenses/aws-sdk-net-License.txt), [aws-sdk-net-Notice.txt](third-party-licenses/aws-sdk-net-Notice.txt) |
| `AWSSDK.SSO` | Apache-2.0 | [aws-sdk-net-License.txt](third-party-licenses/aws-sdk-net-License.txt), [aws-sdk-net-Notice.txt](third-party-licenses/aws-sdk-net-Notice.txt) |
| `AWSSDK.SSOOIDC` | Apache-2.0 | [aws-sdk-net-License.txt](third-party-licenses/aws-sdk-net-License.txt), [aws-sdk-net-Notice.txt](third-party-licenses/aws-sdk-net-Notice.txt) |
| `Google.Protobuf` | BSD-3-Clause | [protobuf-LICENSE.txt](third-party-licenses/protobuf-LICENSE.txt) |
| `Microsoft.Agents.AI.Abstractions` | MIT | [agent-framework-LICENSE.txt](third-party-licenses/agent-framework-LICENSE.txt) |
| `Microsoft.Agents.AI` | MIT | [agent-framework-LICENSE.txt](third-party-licenses/agent-framework-LICENSE.txt) |
| `Microsoft.Extensions.AI.Abstractions` | MIT | [dotnet-extensions-LICENSE.txt](third-party-licenses/dotnet-extensions-LICENSE.txt) |
| `Microsoft.Extensions.AI.Evaluation` | MIT | [dotnet-extensions-LICENSE.txt](third-party-licenses/dotnet-extensions-LICENSE.txt) |
| `Microsoft.Extensions.AI` | MIT | [dotnet-extensions-LICENSE.txt](third-party-licenses/dotnet-extensions-LICENSE.txt) |
| `Microsoft.Extensions.Caching.Abstractions` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-10.0.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-10.0.txt) |
| `Microsoft.Extensions.Compliance.Abstractions` | MIT | [dotnet-extensions-LICENSE.txt](third-party-licenses/dotnet-extensions-LICENSE.txt) |
| `Microsoft.Extensions.Configuration.Abstractions` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Configuration.Binder` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Configuration.CommandLine` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Configuration.EnvironmentVariables` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Configuration.FileExtensions` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Configuration.Json` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Configuration.UserSecrets` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Configuration` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.DependencyInjection` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Diagnostics.Abstractions` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Diagnostics` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.FileProviders.Abstractions` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.FileProviders.Physical` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.FileSystemGlobbing` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Hosting.Abstractions` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Hosting` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Logging.Abstractions` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Logging.Configuration` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Logging.Console` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Logging.Debug` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Logging.EventLog` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Logging.EventSource` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Logging` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.ObjectPool` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-10.0-objectpool.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-10.0-objectpool.txt) |
| `Microsoft.Extensions.Options.ConfigurationExtensions` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Options` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.Primitives` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `Microsoft.Extensions.VectorData.Abstractions` | MIT | [dotnet-extensions-LICENSE.txt](third-party-licenses/dotnet-extensions-LICENSE.txt) |
| `Microsoft.ML.Tokenizers` | MIT | [machinelearning-LICENSE.txt](third-party-licenses/machinelearning-LICENSE.txt), [machinelearning-THIRD-PARTY-NOTICES.txt](third-party-licenses/machinelearning-THIRD-PARTY-NOTICES.txt) |
| `ModelContextProtocol.Core` | Apache-2.0 | [mcp-csharp-sdk-LICENSE.txt](third-party-licenses/mcp-csharp-sdk-LICENSE.txt), [mcp-csharp-sdk-THIRD-PARTY-NOTICES.txt](third-party-licenses/mcp-csharp-sdk-THIRD-PARTY-NOTICES.txt) |
| `ModelContextProtocol` | Apache-2.0 | [mcp-csharp-sdk-LICENSE.txt](third-party-licenses/mcp-csharp-sdk-LICENSE.txt), [mcp-csharp-sdk-THIRD-PARTY-NOTICES.txt](third-party-licenses/mcp-csharp-sdk-THIRD-PARTY-NOTICES.txt) |
| `System.Diagnostics.DiagnosticSource` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `System.Diagnostics.EventLog` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `System.IO.Hashing` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES.txt) |
| `System.IO.Pipelines` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `System.Numerics.Tensors` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-10.0.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-10.0.txt) |
| `System.Text.Encodings.Web` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
| `System.Text.Json` | MIT | [dotnet-LICENSE.txt](third-party-licenses/dotnet-LICENSE.txt), [dotnet-THIRD-PARTY-NOTICES-11.0.1.txt](third-party-licenses/dotnet-THIRD-PARTY-NOTICES-11.0.1.txt) |
