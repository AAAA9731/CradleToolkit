using System.Runtime.InteropServices;
using CradleLoader.Addons.Authoring;

namespace CradleToolkit.Addons.Generation;

[ComVisible(true)]
[Guid("c07cc7a7-31bf-4a18-8acd-a30ea21a0185")]
[ClassInterface(ClassInterfaceType.None)]
public sealed class CradleItemGenerator : AddonSingleFileGenerator
{
    public const string GeneratorName = "CradleItemGenerator";

    protected override AddonDocumentKind Kind => AddonDocumentKind.Item;

    protected override string SourceExtension => ".citem";
}
