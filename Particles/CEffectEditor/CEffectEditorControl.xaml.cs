using CradleLoader.Particles.Debugging;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace CradleToolkit.Particles.CEffectEditor;

public partial class CEffectEditorControl : UserControl
{
    private string? _filePath;
    private bool _loading;
    private bool _isDirty;

    internal bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (_isDirty == value)
                return;
            _isDirty = value;
            DirtyChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal event EventHandler? DirtyChanged;

    /// <summary>"保存"、"调试"按钮要存盘时发出，由 <see cref="CEffectEditorPane"/> 交给 VS 保存，和 Ctrl+S 一样。</summary>
    internal event EventHandler? SaveRequested;

    public CEffectEditorControl()
    {
        InitializeComponent();
    }

    internal void LoadFile(string path)
    {
        _loading = true;
        try
        {
            _filePath = path;
            SourceEditor.Text = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
            IsDirty = false;
            StatusText.Text = path;
        }
        finally
        {
            _loading = false;
        }
    }

    internal void SaveFile(string? path = null)
    {
        string target = string.IsNullOrWhiteSpace(path) ? _filePath ?? string.Empty : path!;
        if (string.IsNullOrWhiteSpace(target))
            throw new InvalidOperationException("The .ceffect document has no file path.");

        File.WriteAllText(target, SourceEditor.Text, new UTF8Encoding(false));
        _filePath = target;
        IsDirty = false;
        StatusText.Text = "Saved " + target;
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);

    [SuppressMessage("Usage", "VSTHRD100:Avoid async void methods", Justification = "WPF routed event handlers must return void; all exceptions are handled in this method.")]
    private async void Debug_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // 推送的是盘上的文件。没存成（出错或取消）时 VS 已经提示过，不推。
            SaveRequested?.Invoke(this, EventArgs.Empty);
            if (IsDirty)
                return;
            IReadOnlyList<CEffectDebugWireFile> files = BuildSnapshot();
            StatusText.Text = $"Pushing {files.Count} .ceffect file(s)…";
            (bool ok, string message) = await CEffectDebugClient.SendAsync(files, TimeSpan.FromSeconds(4));
            StatusText.Text = message;
            if (!ok)
                MessageBox.Show(message, "CEffect Debug", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            MessageBox.Show(ex.Message, "CEffect Debug", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private IReadOnlyList<CEffectDebugWireFile> BuildSnapshot()
    {
        if (string.IsNullOrWhiteSpace(_filePath))
            throw new InvalidOperationException("Save this .ceffect before debugging it.");

        string root = FindProjectRoot(Path.GetDirectoryName(_filePath)!);
        var files = new List<CEffectDebugWireFile>();
        foreach (string path in Directory.EnumerateFiles(root, "*.ceffect", SearchOption.AllDirectories)
                     .Where(path => !IsBuildOutput(root, path))
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            string text = string.Equals(path, _filePath, StringComparison.OrdinalIgnoreCase)
                ? SourceEditor.Text
                : File.ReadAllText(path);
            files.Add(new CEffectDebugWireFile(
                Path.GetFileNameWithoutExtension(path),
                MakeRelativePath(root, path),
                text));
        }

        if (files.Count == 0)
            throw new InvalidOperationException("No .ceffect files were found in the project.");
        return files;
    }

    private static string FindProjectRoot(string directory)
    {
        var current = new DirectoryInfo(directory);
        while (current != null)
        {
            if (current.EnumerateFiles("*.csproj", SearchOption.TopDirectoryOnly).Any())
                return current.FullName;
            current = current.Parent;
        }
        return directory;
    }

    private static bool IsBuildOutput(string root, string path)
    {
        string relative = MakeRelativePath(root, path);
        string first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return first.Equals("bin", StringComparison.OrdinalIgnoreCase)
               || first.Equals("obj", StringComparison.OrdinalIgnoreCase)
               || first.Equals(".git", StringComparison.OrdinalIgnoreCase);
    }

    private static string MakeRelativePath(string root, string path)
    {
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? path.Substring(prefix.Length)
            : path;
    }

    private void SourceEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading)
            IsDirty = true;
    }
}
