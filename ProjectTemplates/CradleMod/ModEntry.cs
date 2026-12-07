using CradleLoader.Loader;

namespace $safeprojectname$
{
    /// <summary>
    /// Code entry of the mod. CradleLoader generates a BepInEx plugin class from Main.cminfo (About\About.xml once packed) that inherits this class,
    /// so do not add [BepInPlugin] here; Awake, Update, Logger and Config work as in any BepInEx plugin.
    /// One entry class per package at most: public, not sealed or abstract.
    /// </summary>
    public class ModEntry : CLMod
    {
        void Awake()
        {
            // Apply Harmony patches here too: new HarmonyLib.Harmony(Info.Metadata.GUID).PatchAll();
            Logger.LogInfo($"{Package.Name} {Package.Version} loaded.");
        }

        /// <summary>Called once after all CradleLoader modules are initialized and every mod's content is registered.</summary>
        protected override void OnDataLoaded()
        {
        }
    }
}
