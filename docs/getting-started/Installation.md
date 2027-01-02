# Installation

This is the recommended path for a new developer:

1. install the runtime package for your database
2. install the `datalinq` CLI
3. generate models from your schema
4. start querying and mutating through the generated model surface

## Choose a Provider

DataLinq 0.9.0 ships two SQL provider packages and one experimental provider-free read backend:

- `DataLinq.MySql`
  - use this for both MySQL and MariaDB
- `DataLinq.SQLite`
  - use this for SQLite
- `DataLinq.Memory`
  - use this for explicitly seeded, read-only in-process models when SQL behavior is not under test

There is no separate MariaDB runtime package. MariaDB support lives in `DataLinq.MySql`.

## Install the Runtime Package

For MySQL or MariaDB:

```bash
dotnet add package DataLinq.MySql
```

For SQLite:

```bash
dotnet add package DataLinq.SQLite
```

For the experimental read-only Memory backend:

```bash
dotnet add package DataLinq
dotnet add package DataLinq.Memory
```

Keep DataLinq package versions aligned. Memory is not a replacement for provider-backed tests; see [DataLinq.Memory](../backends/Memory.md) for its exact query and lifecycle boundary.

DataLinq 0.9.0 is published on NuGet. See the [0.9.0 release notes](../releases/0.9.md) for upgrade guidance and the [published changelog](../../CHANGELOG.md) for release history.

## Install the CLI

The CLI is used for configuration-driven tasks such as model generation and schema SQL generation.

```bash
dotnet tool install --global DataLinq.CLI
```

## Target Frameworks

DataLinq 0.10 targets **.NET 10 and .NET 11**, including the CLI. Applications on .NET 8 or 9 should stay on 0.9.x (0.9.3 is the latest compatible release). To upgrade, retarget the application first, update all DataLinq packages together and rebuild generated models. Install the SDK for the target you choose. Contributors building the 0.10 branch need the .NET 11 SDK and both runtimes.

## Compiler Host Prerequisite

Target framework and compiler host are separate compatibility axes.

The source generator is built against `Microsoft.CodeAnalysis.CSharp` 5.0.0. Visual Studio builds therefore require **Visual Studio 2026 version 18.0 or newer**. Command-line builds require a .NET SDK/compiler host containing Roslyn 5.0 or newer. The IDE must also support the selected SDK.

See [Platform Compatibility](../Platform%20Compatibility.md#compiler-host-compatibility) for the full distinction and Microsoft's [Roslyn package version mapping](https://learn.microsoft.com/en-us/visualstudio/extensibility/roslyn-version-support?view=visualstudio).

## What to Do Next

After installation, move straight to:

- [Configuration and Model Generation](Configuration%20and%20Model%20Generation.md)

That is where the real onboarding starts, because DataLinq becomes useful once your generated model surface exists.
