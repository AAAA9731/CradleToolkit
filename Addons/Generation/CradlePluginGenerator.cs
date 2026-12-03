using System.Runtime.InteropServices;
using CradleLoader.Addons.Authoring;

namespace CradleToolkit.Addons.Generation;

[ComVisible(true)]
[Guid("cb7f23e2-8c4d-4d38-9a92-04b76ff7439e")]
[ClassInterface(ClassInterfaceType.None)]
public sealed class CradlePluginGenerator : AddonSingleFileGenerator
{
    public const string GeneratorName = "CradlePluginGenerator";

    protected override AddonDocumentKind Kind => AddonDocumentKind.Plugin;

    protected override string SourceExtension => ".cplugin";
}
