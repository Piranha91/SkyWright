# Vendored packages

`nuget.config` makes this folder the only source of the package `Nifly`; nuget.org serves every other package.

## Nifly 1.1.0-housecarl.4 (`Nifly.1.1.0-housecarl.4.nupkg`)

- **What it is:** a build of NiflySharp, the C# NIF (mesh) library by ousnius, that SkyWright reads meshes with
  (SkyWright.Core, SkyWright.Engine and every program on them, niflyprobe, and viewprobe and the app through
  SkyRender). The assembly is `NiflySharp 1.1.0.0`; its public API is Nifly 1.1.0's plus one class, `NifLoadErrors`.
- **Source:** commit `55da70711949f77b879dcf5b1d2f9c18a2405792` of https://github.com/Avick3110/NiflySharp (the package's
  own metadata names the same commit). That is upstream https://github.com/ousnius/NiflySharp at
  `7b55e88a749fd6b6b5ca23a1c18f4b1aed207634`, the commit Nifly 1.1.0 was built from, plus three commits: every count,
  string length and unknown-block size is bounded by the bytes left in the file, and a block that reads past its stored
  size stops the load (a malformed mesh throws `InvalidDataException` instead of allocating gigabytes); a lock-free cache
  of each element type's smallest size; a count inside a block is bounded by what the block's stored size has left, and a
  size disagreement is tagged `NifLoadErrors.BlockSizeMismatchKey`.
- **Where this copy came from:** houseCARL's `packages/local` at the pin `0ddd0592` (houseCARL commit `110991fc` pinned
  it), byte for byte: SHA-256 `4fd77c562a85981a537e64bed6bccdce43c3ad6a0f2f2879e8a57795ca97f882`, 845,152 bytes.
- **Licence:** GPL-3.0-only, the same as SkyWright. The package carries its licence text; `Nifly-LICENSE.txt` is that file,
  taken out of the package unchanged.
- **Dependencies:** `miniball-devel0` 1.0.4, from nuget.org.

Changing this build (another fork commit, or upstream Nifly) is its own step: new package file, version in
`SkyWright.Core`, `SkyWright.Engine` and `niflyprobe`, this note and the notice row together.
