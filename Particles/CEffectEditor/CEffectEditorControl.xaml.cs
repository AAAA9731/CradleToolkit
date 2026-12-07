using CradleLoader.Particles;
using Microsoft.VisualStudio.Shell;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CradleToolkit.Localization;

namespace CradleToolkit.Particles.CEffectEditor;

public partial class CEffectEditorControl : UserControl
{
    /// <summary>Milliseconds the source must stay unchanged before reparsing, so typing does not parse on every key.</summary>
    private const int ReparseDelayMs = 300;

    private readonly DispatcherTimer _reparseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ReparseDelayMs) };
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

    /// <summary>Raised when the Save button wants to save; <see cref="CEffectEditorPane"/> hands it to VS, same as Ctrl+S.</summary>
    internal event EventHandler? SaveRequested;

    public CEffectEditorControl()
    {
        InitializeComponent();
        _reparseTimer.Tick += ReparseTimer_Tick;
    }

    internal void LoadFile(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _loading = true;
        _reparseTimer.Stop();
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
        Reparse();
    }

    internal void SaveFile(string? path = null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string target = string.IsNullOrWhiteSpace(path) ? _filePath ?? string.Empty : path!;
        if (string.IsNullOrWhiteSpace(target))
            throw new InvalidOperationException(Strings.Particles_TheCeffectDocumentHasNoFile);

        SafeFile.WriteAllText(target, SourceEditor.Text, new UTF8Encoding(false));
        _filePath = target;
        IsDirty = false;
        StatusText.Text = Strings.Particles_Saved + target;
        ShowFileName();
    }

    /// <summary>Call after rename or Save As: the title and the file name in parse errors change, and parsing uses the file name too.</summary>
    internal void UpdateFilePath(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _filePath = path;
        Reparse();
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);

    private void SourceEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading)
            return;
        IsDirty = true;
        _reparseTimer.Stop();
        _reparseTimer.Start();
    }

    private void ReparseTimer_Tick(object? sender, EventArgs e)
    {
        _reparseTimer.Stop();
        Reparse();
    }

    /// <summary>
    /// Parses the current text with the same parser and file name as CradleCEffectGenerator.Build, then refreshes the title, counts, list and problems.
    /// The problems listed here are the ones the build reports.
    /// </summary>
    private void Reparse()
    {
        ShowFileName();
        var rows = new List<CEffectSectionRow>();
        var problems = new List<string>();
        bool parsed = false;
        try
        {
            CEffectOutline outline = CEffectSyntax.Parse(SourceEditor.Text, Path.GetFileName(_filePath ?? string.Empty));
            rows.AddRange(outline.Sections.Select(section => new CEffectSectionRow(section)));
            parsed = true;
        }
        catch (InvalidDataException ex)
        {
            problems.Add(ex.Message);
        }

        EffectList.ItemsSource = rows;
        DetailsText.Text = parsed ? Summarize(rows) : Strings.Particles_FixTheProblemBelowToCount;
        if (!parsed)
            EffectsNote.Text = Strings.Particles_TheListAppearsOnceTheProblem;
        else if (rows.Count == 0)
            EffectsNote.Text = Strings.Particles_NoEffectsYetWriteASection;
        else
            EffectsNote.Text = string.Empty;

        ProblemList.ItemsSource = problems;
        NoProblemsText.Text = problems.Count == 0 ? Strings.Particles_NoProblems : string.Empty;
    }

    private void ShowFileName() =>
        TitleText.Text = _filePath is null ? Strings.Particles_CEffectEditor : Path.GetFileName(_filePath);

    /// <summary>Like "3 particles · 1 timeline · 0 attack ghosts"; "No effects yet" when there are no sections.</summary>
    private static string Summarize(IReadOnlyList<CEffectSectionRow> rows)
    {
        if (rows.Count == 0)
            return Strings.Particles_NoEffectsYet;
        int particles = rows.Count(row => row.Kind == CEffectSectionKind.Particle);
        int timelines = rows.Count(row => row.Kind == CEffectSectionKind.Timeline);
        int attackGhosts = rows.Count(row => row.Kind == CEffectSectionKind.AttackGhost);
        return Plural(particles, Strings.Particles_Particle, Strings.Particles_Particles) + " · "
               + Plural(timelines, Strings.Particles_Timeline, Strings.Particles_Timelines) + " · "
               + Plural(attackGhosts, Strings.Particles_AttackGhost, Strings.Particles_AttackGhosts);
    }

    private static string Plural(int count, string singular, string plural) =>
        count + " " + (count == 1 ? singular : plural);

    private void SectionRow_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is CEffectSectionRow row)
            GoToLine(row.Line);
    }

    /// <summary>Puts the caret at the start of line <paramref name="line"/>, scrolls it into view and focuses the source box.</summary>
    private void GoToLine(int line)
    {
        int index = FindLineStart(SourceEditor.Text, line);
        SourceEditor.CaretIndex = index;
        SourceEditor.Focus();
        SourceEditor.ScrollToLine(SourceEditor.GetLineIndexFromCharacterIndex(index));
        Rect caret = SourceEditor.GetRectFromCharacterIndex(index);
        if (!caret.IsEmpty)
            SourceEditor.BringIntoView(caret);
    }

    /// <summary>Index of the start of line <paramref name="line"/> (1-based); line breaks follow the parser: \r\n, \n, \r.</summary>
    private static int FindLineStart(string text, int line)
    {
        int index = 0;
        for (int current = 1; current < line && index < text.Length; current++)
        {
            while (index < text.Length && text[index] != '\r' && text[index] != '\n')
                index++;
            if (index < text.Length && text[index] == '\r')
                index++;
            if (index < text.Length && text[index] == '\n')
                index++;
        }
        return index;
    }
}
