using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CradleToolkit.Mod;
using EnvDTE;
using Microsoft.VisualStudio.Shell;
using CradleToolkit.Localization;

namespace CradleToolkit.Particles.ProjectSystem;

/// <summary>
/// Post-processing of .ceffect files in the project: on creation, the section names from the template become "modIdPrefix_fileName". Particle and timeline KEYs share one space across all mods,
/// so without the prefix two mods that both create Sparks would collide (duplicates are skipped as a whole file).
/// </summary>
internal static class CEffectFileCoordinator
{
    static readonly Regex NamePattern = new(@"^[A-Za-z0-9_]+$");

    /// <summary>
    /// Just added from the template: while the particle section <c>/* ___ fileName_spark ___ */</c> is still there, renames it, the timeline section <c>SETTER.fileName_preview</c>
    /// and the timeline line that references the particle to "modIdPrefix_fileName_...". The prefix is the Id in Main.cminfo at the project root; if it cannot be read, nothing happens.
    /// Section names the author has already changed are left alone.
    /// Call before VS opens the new file; it normally writes to disk, and if the file is already open, <see cref="ProjectFileText"/> edits the editor buffer.
    /// </summary>
    internal static void OnItemAdded(ProjectItem item)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? path = TryGetPath(item);
        if (path == null || !string.Equals(Path.GetExtension(path), ".ceffect", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (!NamePattern.IsMatch(name))
            {
                return;
            }

            string? id = ModIdReader.ReadFor(item);
            if (id == null)
            {
                return;
            }

            string particle = name + "_spark";
            string particleHeader = "/* ___ " + particle + " ___ */";
            string timelineHeader = "/* ___ SETTER." + name + "_preview ___ */";

            string[] lines = ProjectFileText.Read(path).Split('\n');
            if (!Array.Exists(lines, line => line.TrimEnd('\r') == particleHeader))
            {
                return;
            }

            string keyPrefix = ModIdReader.ToPrefix(id) + "_";
            string newParticle = keyPrefix + particle;
            string newTimelineHeader = "/* ___ SETTER." + keyPrefix + name + "_preview ___ */";
            string newParticleHeader = "/* ___ " + newParticle + " ___ */";

            // Line endings (the trailing \r) are kept; only the line content is replaced.
            for (int i = 0; i < lines.Length; i++)
            {
                string bare = lines[i].TrimEnd('\r');
                string tail = lines[i].Substring(bare.Length);
                if (bare == particleHeader)
                {
                    lines[i] = newParticleHeader + tail;
                }
                else if (bare == timelineHeader)
                {
                    lines[i] = newTimelineHeader + tail;
                }
                else if (bare == particle)
                {
                    // The timeline line that references the particle.
                    lines[i] = newParticle + tail;
                }
            }

            ProjectFileText.Write(path, string.Join("\n", lines), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            // The new file is already in the project; this is only cleanup, and errors must not affect it.
            ToolkitOutput.Warning(Strings.Particles_CouldNotAddTheModId + path + Strings.Particles_Symbol + ex.Message);
        }
    }

    private static string? TryGetPath(ProjectItem item)
    {
        try
        {
            // DTE FileNames indexes start at 1.
            return item.FileNames[1];
        }
        catch
        {
            return null;
        }
    }
}
