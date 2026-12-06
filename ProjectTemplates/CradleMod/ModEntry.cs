using CradleLoader.Loader;

namespace $safeprojectname$
{
    /// <summary>
    /// 模组的代码入口。CradleLoader 按 Main.cminfo（打包后是 About\About.xml）生成 BepInEx 插件类并继承这个类，
    /// 所以这里不写 [BepInPlugin]；Awake、Update、Logger、Config 和普通 BepInEx 插件一样用。
    /// 一个包最多一个入口类：public，不能是 sealed 或 abstract。
    /// </summary>
    public class ModEntry : CLMod
    {
        void Awake()
        {
            // Harmony 补丁也在这里打：new HarmonyLib.Harmony(Info.Metadata.GUID).PatchAll();
            Logger.LogInfo($"{Package.Name} {Package.Version} loaded.");
        }

        /// <summary>CradleLoader 各模块初始化完、所有模组的内容都登记好之后调用一次。</summary>
        protected override void OnDataLoaded()
        {
        }
    }
}
