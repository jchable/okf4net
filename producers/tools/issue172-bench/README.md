# MSBuild query benchmark (#172)

Run from the worktree root with the .NET 10 SDK or newer and the producer's NuGet
dependencies available. The harness generates and restores 24 package-free SDK
projects under its build output, outside the measured query loop. Each run starts
with degree 1 as the byte-comparison baseline. The generated fixture is left on
disk at the location printed by the harness.

```powershell
dotnet build producers/tools/issue172-bench/QueryBench.csproj -c Release -p:NuGetAudit=false
dotnet producers/tools/issue172-bench/bin/Release/net10.0/OkfProducer.Tests.dll 1 2 4 8
dotnet producers/tools/issue172-bench/bin/Release/net10.0/OkfProducer.Tests.dll --cold-only 1 8 8 8 8 8 8 8 8 8 8
```

See the [producer README](../../README.md#parallel-msbuild-query-measurement-172)
for the fixture shape and historical timings.
