using CradleLoader.Res;
using UnityEngine;

namespace $rootnamespace$
{
    /// <summary>
    /// 素材绑定类：游戏启动时 CradleLoader 从包的 Res\$safeitemname$\ 读取文件，填进打了 [CLResource] 的静态字段，
    /// 之后直接用 $safeitemname$.字段名。字段类型决定素材种类：Texture2D、XX.MImage、AudioClip、byte[]、
    /// PxlsCharacterHandle、VideoHandle；路径相对这个文件夹，扩展名可以省略。
    /// </summary>
    [CLResourceFolder("$safeitemname$")]
    public static class $safeitemname$
    {
        // Res\$safeitemname$\icon.png
        // [CLResource("icon")]
        // public static Texture2D Icon;
    }
}
