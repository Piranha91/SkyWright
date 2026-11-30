# MO2 folder settings

`Mo2Instance.Folders` owns folder resolution for the app, probes and integration module. It reads `base_directory`, `mod_directory`, `profiles_directory` and `overwrite_directory` only from `[Settings]`, using the existing Qt value decoder. Each explicit folder must be an absolute usable path. Missing folder keys use `%BASE_DIR%/mods`, `%BASE_DIR%/profiles` and `%BASE_DIR%/overwrite`; a missing base key means the instance directory. `%BASE_DIR%` is case-sensitive. An empty, relative or invalid explicit setting refuses with a remedy instead of falling back. An invalid base is harmless only when all three explicit absolute folders avoid it.

`Folders` resolves names without selecting a profile or requiring an overwrite directory to exist. A missing INI supports intentionally portable synthetic fixtures. `Resolve` and `Validate` require a usable instance, profile and game. The launcher supports relocated folders; selecting a relocated profile uses its known instance rather than searching arbitrary ancestors for one.

`Mo2FolderPaths.InstanceRoots` contains the actual instance and valid base directories. The output and work-folder policies use those roots and the independently resolved mods, profiles and overwrite paths. In-process output checks receive instance roots explicitly through `HousecarlCalls.Open` and `LoadOrderService.WithExplicitPaths`; explicit mode does not read an INI or infer an instance or overwrite directory from the mods folder's parent. This avoids rejecting a valid sibling output folder when the mods folder was relocated.

Runtime consumers pass the resolved folders to `Mo2LoadOrder`. The shared PatchIndex and module pool/FOMOD tools use its composition reader, including the S43 plugins.txt decoder. `modlist.txt` and `loadorder.txt` decode strictly as UTF-8 or the encoding named by a Unicode BOM; malformed bytes name the file and refuse instead of replacing characters.

Python calls the read-only `--mo2-folders-json INSTANCE` bridge in orderprobe or the integration module's poolprobe. Optional `--profile NAME --game DIR` also returns the composition and resolved order. The bridge starts no game or index, and Python owns no separate INI parser or portable-layout rule. Errors are a sentence and exit code 2.

S70 tests cover independently relocated folders, invalid explicit settings, default folders, output refusals, actual binder writes, Unicode paths, strict profile decoding, and both compiled bridge entry points. Explicit-path overwrite support is tracked separately as S72.
