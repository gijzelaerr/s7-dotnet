# Releasing

Releases go to NuGet as `Gijzelaerr.S7`, published by
`.github/workflows/release.yml` when a GitHub release is published. The workflow uses NuGet
trusted publishing, so no API key is stored in the repository.

## One-time setup

1. On [nuget.org](https://www.nuget.org), under your account's Trusted Publishing settings, add a
   policy for the repository `gijzelaerr/s7-dotnet`, workflow file `release.yml` and
   environment `nuget`.
2. In the repository settings, create the environment `nuget` (optionally with required
   reviewers) and add the variable `NUGET_USER` with your nuget.org user name (the profile
   name, not the email address).

## Each release

1. Set `<Version>` in `Directory.Build.props` to the release version and date the
   `CHANGELOG.md` section in a pull request, and merge it.
2. Publish a GitHub release whose tag is `v` plus that version, for example `v0.1.0`, with the
   release notes.
3. The workflow checks the tag, runs the tests and the python-snap7 integration checks, packs the package and
   pushes it to nuget.org.
4. Move `<Version>` to the next version and add an `Unreleased` section to the changelog.

`dotnet pack S7.slnx -c Release -o artifacts` builds the package locally.
