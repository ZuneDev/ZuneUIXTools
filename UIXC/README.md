# UIXC

UIXC is a command-line tool for working with UIX and Iris applications.

## Usage

It is generally recommended to call UIXC from a directory containing the target
application's DLLs, so that future iterations of the tool can automatically
discover and load required assemblies.

### `decompile`

Decompiles one or more UIB files into a human-readable format. Not all UIB is supported yet; some control flow
structures are not yet implemented, and data mappings are not handled.

Minimal usage:
```bash
UIXC decompile <uix-input-path> -l <target-language> -o <output-directory>
```

Typical usage:
```bash
./UIXC decompile 'clr-res://ZuneShell!RCDATA/MINIMODE.UIX' -l xml \
    -I '~/repos/ZuneDev/ZuneShell.dll/ZuneHost/bin/x64/Debug/net8.0' \
    -A ZuneShell.dll -A UIXControls.dll -A ZuneDBApi.dll -A StrixMusic.Sdk.dll \
    --ir 'res://ZuneShellResources!>clr-res://ZuneShell!RCDATA/' \
    --ir 'res://ZuneMarketplaceResources!>clr-res://ZuneShell!RCDATA.Marketplace/' \
    --ir 'res://UIXControls!>clr-res://UIXControls!' \
    -o /tmp/UIXC/decomp
```

| **Option**         | **Description**                                                                          |
|:-------------------|:-----------------------------------------------------------------------------------------|
| `-l`/`--lang`      | Language to decompile to. Can be `xml` or `asm`.                                         |
| `-o`/`--output`    | Directory to output the decompiled files to.                                             |
| `--symbols`        | Directory to output the symbol files to.                                                 |
| `-I`               | Additional directories to search for imported files in.                                  |
| `-A`               | External assemblies to load. May include code or UIX resources.                          |
| `--ir`             | Sets import redirects, formatted as `{inputPrefix}>{prefixToReplaceWith}`.               |
| `-t`/`--dataTable` | Shared data table (`_DATATABLE.UIB`) to load. Not necessary when loading from resources. |
| `--verbose`        | Increases log verbosity.                                                                 |

### `compile`

Compiles one or more UIX source files into UIB.

Minimal usage:
```bash
UIXC compile <compilands> -o <output-directory>
```

| **Option**         | **Description**                                                                          |
|:-------------------|:-----------------------------------------------------------------------------------------|
| `-o`/`--output`    | Directory to output the compiled files to.                                               |
| `-I`               | Additional directories to search for imported files in.                                  |
| `-A`               | External assemblies to load. May include code or UIX resources.                          |
| `--ir`             | Sets import redirects, formatted as `{inputPrefix}>{prefixToReplaceWith}`.               |
| `-t`/`--dataTable` | Shared data table (`_DATATABLE.UIB`) to load. Not necessary when loading from resources. |
| `--verbose`        | Increases log verbosity.                                                                 |

### `debug`

***EXPERIMENTAL.***
Starts a debug client that automatically connects to a server hosted in an Iris
application. If the connection string uses the TCP URI scheme, the client will
attempt to connect to the server using the older Iris-specific protocol.
Otherwise, the client will use the Debug Adapter Protocol.

Minimal usage:
```bash
UIXC debug -u <connection-string> \
    -s <symbol-directory> --sources <sources-directory>
```

| **Option**         | **Description**                                                                                                                                       |
|:-------------------|:------------------------------------------------------------------------------------------------------------------------------------------------------|
| `-u`/`--server`    | Connection string used to connect to the debug server.                                                                                                |
| `-s`/`--symbols`   | Directory to read debug symbols from.                                                                                                                 |
| `-d`/`--decompile` | Enables automatic decompilation of the current file when a breakpoint is hit. Generated symbols will be written to the symbol directory if specified. |
| `--verbose`        | Increases log verbosity.                                                                                                                              |

Typical usage:

*Windows:*
```pwsh
UIXC debug -u \\.\pipe\IrisUIX_OpenZune_WPFHost --symbols "E:\Repos\ZuneDev\ZuneUIXTools\test\syms" --sources "E:\Repos\ZuneDev\ZuneUIXTools\test"
```

*Linux:*
```bash
UIXC debug -u ./IrisUIX_OpenZune_WPFHost \
    --symbols "~\repos\ZuneDev\ZuneUIXTools\test\syms" \
    --sources "~\repos\ZuneDev\ZuneUIXTools\test"
```

### Subcommands

Once the client has connected to the debug server, the following subcommands are
available:

| **Name**                                  | **Description**                                                                                          |
|:------------------------------------------|:---------------------------------------------------------------------------------------------------------|
| `b`/`break` `<file-path> 0x<offset-hex>`  | Sets a breakpoint at the specified offset in the given file.                                             |
| `b`/`break` `<file-path> <line> <column>` | Sets a breakpoint at the specified line and column in the given file. Requires symbols to work properly. |
| `c`/`continue`                            | Resumes execution.                                                                                       |
| `s`/`step`                                | Steps execution forward by one instruction.                                                              |
| `exit`/`quit`                             | Stops the debugging session.                                                                             |

### `resx`

Generates a .NET Resource XML (`.resx`) file containing all files in the source
directory.  When compiled into a .NET assembly, Iris's resource manager can
load resources using the `clr-res://` protocol.

Minimal usage:
```bash
UIXC debug -i <input-directory> -o <output-file>
```

| **Option**         | **Description**                                                                                                                                       |
|:-------------------|:------------------------------------------------------------------------------------------------------------------------------------------------------|
| `-i`/`--input`     | Directory containing the raw resources. Note that this directory is _not_ searched recursively.                                                       |
| `-o`/`--output`    | Path to write the `.resx` file to.                                                                                                                    |
| `--verbose`        | Increases log verbosity.                                                                                                                              |
