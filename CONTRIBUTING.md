# Contributing

Read [the contract](docs/contract.md) first. Every change is checked against it.

## A change to a mod

1. Build and test: `tools/test`, then `tools/pack <game> <Mod>`.
2. Try it on a real dedicated server. Say in the pull request which build you
   tested on and what you saw in the log.
3. Bump the version in all three places (`<Mod>.csproj`, `Plugin.Version`,
   `package/manifest.json`) and add a `CHANGELOG.md` entry. `tools/pack`
   refuses to build if they disagree.

## A new mod

`tools/new-mod <game> <Name>` creates it in the house shape. Keep the logic
that decides what to do apart from the code that touches the game, so it can
be tested without the game (see `games/valheim/WorldSettings/src/Reconciler.cs`).

## Descriptions

A setting's description says what the game does with it, found where the game
reads it. Two of Valheim's rates run the opposite way to their names; the only
way to know that is to look. If you are not sure what a setting does, say so
rather than guess.

## A new game

Add `games/<game>/` with a `Directory.Build.props` (copy Valheim's: set
`Game`, `GameTitle`, `GameType`, `LoaderPack`, `GameRefProbe` and the
`GameReference` list) and a `refs.txt`. Game assemblies stay out of git.
