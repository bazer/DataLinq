# Packed application testing consumer

This executable references the exact candidate version of `DataLinq.Testing`. Each target uses the matching Microsoft DI version and verifies that a conflicting factory leaves a borrowed fixture usable after host disposal. Its generated model lives in the consumer assembly and includes a converted composite key, a required parent and an optional parent. It provisions the fixture, replaces a keyed registration, seeds both rows, checks relation cache freshness, and looks up the child again after clearing the cache.

Pack the release projects locally, then run the verifier with the candidate version and archive directory.

```powershell
.\publish-nuget.ps1 -PackOnly -Version $version -PackageOutputPath $feed
.\tests\fixtures\W6Consumer\Verify.ps1 -CandidateDirectory $feed -CandidateVersion $version
```

The verifier uses an isolated package cache, maps DataLinq IDs to the candidate feed, compares restored archive hashes and checks each target's dependency graph. It builds and executes on the actual .NET 10 and 11 runtimes. `-DependencySource` accepts a local NuGet feed for offline external dependencies. Build outputs and restore assets are retained under `artifacts/w6-consumers/`.
