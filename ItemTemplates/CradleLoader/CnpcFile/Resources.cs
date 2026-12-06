using CradleLoader.Res;
using CradleLoader.Res.Pxls;

namespace $rootnamespace$
{
    /// <summary>
    /// $fileinputname$.cnpc 的角色资源占位。Template.cnpc 的 CharacterResource 指向这里的 Helper。
    /// 把 CLResource 的路径换成你自己的 PXLS 角色资源；换了类名或字段名，.cnpc 里的 CharacterResource 也要改。
    /// </summary>
    [CLResourceFolder("NPC/$safeitemname$")]
    public static class $safeitemname$Resources
    {
        [CLResource("helper")]
        public static PxlsCharacterHandle Helper;
    }
}
