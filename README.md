# Microsoft Iris Tools
A set of libraries and tools for working with [Microsoft Iris UI](https://github.com/ZuneDev/MicrosoftIris).
This is a work-in-progress: there will be bugs and missing features. Currently,
only [Iris 4](https://zunedev.github.io/Wiki/Zune%20software/Iris#4x) is
supported.

## UIXC
A command-line tool for working with UIX files, including disassembly,
decompilation, and symbol resolution. See the [UIXC README](UIXC/README.md)
for more information.

## Microsoft.Iris.Asm
`UIX.Asm` is an extension library providing support for [UIX Assembly](https://zunedev.github.io/Wiki/Zune%20software/Iris/uix-assembly/),
a custom Assembly-like language for UIB instructions. Allows for a mostly direct
conversion of UIB compiled UIX files into a human-readable format. However, due
to its direct nature, UIXA disassemblies generally cannot be recompiled to UIB.
Disassembly is only recommended when decompiling to UIX XML fails.

Use [UIXC](#uixc)'s `decompile` command with `-l asm` to disassemble UIB files
to UIXA.

The [Iris UIX](https://marketplace.visualstudio.com/items?itemName=YoshiAsk.uixa)
extension for VS Code provides syntax highlighting for UIXA.

## Microsoft.Iris.DebugAdapter
A set of libraries implementing both sides of the [Debug Adapter Protocol](https://microsoft.github.io/debug-adapter-protocol/)
for Iris applications. The DAP server is intended to be hosted within the target
Iris application, while the DAP client can be any tool supporting the protocol.

[UIXC](#uixc) can be used as a bare-bones DAP client for Iris applications.
In the future, the [Iris UIX](https://marketplace.visualstudio.com/items?itemName=YoshiAsk.uixa)
extension for VS Code may provide a more featureful DAP client in a real IDE.
