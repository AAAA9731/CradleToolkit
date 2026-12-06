using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CradleToolkit.Lang
{
    /// <summary>一份 .clang 支持的语言：代码 + 显示名 + 启用开关（决定是否在表格里出现一列/参与生成）。</summary>
    public partial class ClangLanguageViewModel : ObservableObject
    {
        [ObservableProperty][NotifyPropertyChangedFor(nameof(Label))] private string code = "";
        [ObservableProperty][NotifyPropertyChangedFor(nameof(Label))] private string displayName = "";
        [ObservableProperty] private bool enabled = true;

        /// <summary>这门语言下还没填文案的 Key 数量，由 <see cref="ClangEditorViewModel.RefreshLanguageStats"/> 统一刷新，语言条上显示成一个小徽标。</summary>
        [ObservableProperty][NotifyPropertyChangedFor(nameof(HasMissing))] private int missingCount;

        /// <summary>语言条上显示的名字：没填显示名就退回代码，不留空白 chip。</summary>
        public string Label => string.IsNullOrWhiteSpace(DisplayName) ? Code : DisplayName;

        public bool HasMissing => MissingCount > 0;
    }

    /// <summary>.clang 表格编辑器的数据模型：一份 .clang 文件对应一张表，行 = Key，语言列按 <see cref="Languages"/> 动态出现。</summary>
    public partial class ClangEditorViewModel : ObservableObject
    {
        [ObservableProperty] private bool isDirty;

        /// <summary>状态栏右侧那行提示（"已保存并生成代码"之类），纯展示用，不参与存盘。</summary>
        [ObservableProperty] private string statusMessage = "";

        /// <summary>首次打开读不出来时为 true：表格和工具栏都收起，不存盘，<see cref="StatusMessage"/> 里是原因。</summary>
        [ObservableProperty][NotifyPropertyChangedFor(nameof(CanEdit))] private bool isReadOnly;

        /// <summary>能不能编辑（不是只读）。</summary>
        public bool CanEdit => !IsReadOnly;

        /// <summary>加载/批量导入期间挂起统计与脏标记，省得一行一行地重算、也别把"刚打开"算成已修改。</summary>
        bool suspendTracking;

        public ClangEditorViewModel()
        {
            Rows.CollectionChanged += Rows_CollectionChanged;
            Languages.CollectionChanged += Languages_CollectionChanged;
        }

        public ObservableCollection<ClangRowViewModel> Rows { get; } = new();

        public ObservableCollection<ClangLanguageViewModel> Languages { get; } = new();

        /// <summary>状态栏/空状态提示用。</summary>
        public int RowCount => Rows.Count;

        public bool IsEmpty => Rows.Count == 0;

        public int EnabledLanguageCount => Languages.Count(l => l.Enabled && !string.IsNullOrEmpty(l.Code));

        /// <summary>
        /// 读文件进表格。<paramref name="isReload"/> 为 false（首次打开）时读不出来就转只读、说明原因，
        /// 不给空表（空表一保存就会把原文件覆盖掉）；为 true（外部改动后重新载入）时把异常原样抛出去，
        /// 表格里的内容一点不动，由窗格提示并保留编辑器里的版本。
        /// </summary>
        public void LoadFromFile(string path, bool isReload)
        {
            ClangDocument doc;
            string? readError = null;
            try
            {
                doc = ClangDocument.Load(path);
            }
            catch (Exception ex) when (!isReload)
            {
                doc = new ClangDocument();
                readError = ex.Message;
            }

            suspendTracking = true;
            try
            {
                Rows.Clear();
                Languages.Clear();

                foreach (ClangLanguage lang in doc.Languages)
                {
                    Languages.Add(new ClangLanguageViewModel { Code = lang.Code, DisplayName = lang.DisplayName, Enabled = lang.Enabled });
                }

                foreach (ClangEntry e in doc.Entries)
                {
                    if (string.IsNullOrEmpty(e.Key)) continue;
                    var row = new ClangRowViewModel { Key = e.Key, Comment = e.Comment, NeutralValue = e.NeutralValue ?? "" };
                    row.ReplaceLanguageValues(e.Values);
                    Rows.Add(row);
                }
            }
            finally
            {
                suspendTracking = false;
            }

            RefreshCounts();
            IsReadOnly = readError != null;
            StatusMessage = readError ?? "";
            IsDirty = false;
        }

        public void SaveToFile(string path)
        {
            var doc = new ClangDocument();

            foreach (ClangLanguageViewModel lang in Languages)
            {
                if (string.IsNullOrWhiteSpace(lang.Code)) continue;
                doc.Languages.Add(new ClangLanguage { Code = lang.Code, DisplayName = lang.DisplayName, Enabled = lang.Enabled });
            }

            for (int i = 0; i < Rows.Count; i++)
            {
                ClangRowViewModel row = Rows[i];

                // 没有 Key 的行不能悄悄丢掉（那样它的全部文案都没了）：整次保存失败，文件保持原样，让用户补上 Key 或者删掉这一行。
                if (string.IsNullOrWhiteSpace(row.Key))
                    throw new InvalidOperationException($"Row {i + 1} has no key. Fill in its key or delete the row, then save again.");

                var entry = new ClangEntry(row.Key, row.NeutralValue, row.Comment);
                foreach (var kv in row.LanguageValues)
                {
                    entry.Values[kv.Key] = kv.Value;
                }
                doc.Entries.Add(entry);
            }

            doc.Save(path);

            IsDirty = false;
        }

        /// <summary>新增一个 Key（可以顺带带上说明和中性值，都是「新增 Key」对话框里一次填好的）。</summary>
        public ClangRowViewModel AddKey(string key, string comment = null, string neutralValue = null)
        {
            if (string.IsNullOrWhiteSpace(key) || ContainsKey(key)) return null;

            var row = new ClangRowViewModel
            {
                Key = key,
                Comment = string.IsNullOrWhiteSpace(comment) ? null : comment,
                NeutralValue = neutralValue ?? "",
            };
            Rows.Add(row);
            IsDirty = true;
            return row;
        }

        public bool ContainsKey(string key) => Rows.Any(r => string.Equals(r.Key, key, StringComparison.Ordinal));

        public void RemoveKey(ClangRowViewModel row)
        {
            if (Rows.Remove(row)) IsDirty = true;
        }

        /// <summary>检查 <paramref name="newKey"/> 能不能当这一行的 Key：不能空，也不能和别的行重名。能用返回 null，否则返回原因（英文，直接给用户看）。</summary>
        public string? KeyProblem(ClangRowViewModel row, string newKey)
        {
            if (string.IsNullOrWhiteSpace(newKey)) return "Key cannot be empty.";
            if (Rows.Any(r => r != row && r.Key == newKey)) return $"\"{newKey}\" is already the key of another row.";
            return null;
        }

        public bool RenameKey(ClangRowViewModel row, string newKey)
        {
            if (KeyProblem(row, newKey) != null) return false;
            row.Key = newKey;
            IsDirty = true;
            return true;
        }

        /// <summary>新增一种语言（重复代码不区分大小写去重）；新语言默认启用。</summary>
        public bool AddLanguage(string code, string displayName)
        {
            code = code?.Trim();
            if (string.IsNullOrEmpty(code) || ContainsLanguage(code))
                return false;

            Languages.Add(new ClangLanguageViewModel
            {
                Code = code,
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? code : displayName,
                Enabled = true,
            });
            IsDirty = true;
            return true;
        }

        public bool ContainsLanguage(string code) =>
            !string.IsNullOrEmpty(code) && Languages.Any(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// 移除一种语言：只从语言列表里摘掉（表格里的那一列消失、不再参与生成），已经写过的
        /// 各行文案原样留在 <see cref="ClangRowViewModel.LanguageValues"/> 里不删——万一是手滑删的，
        /// 重新用同样的代码 <see cref="AddLanguage"/> 能找回来。
        /// </summary>
        public void RemoveLanguage(ClangLanguageViewModel language)
        {
            if (Languages.Remove(language)) IsDirty = true;
        }

        /// <summary>CSV 导入这种批量改动用：期间不逐行重算统计，结束后统一刷一次。</summary>
        public void BeginBatch() => suspendTracking = true;

        public void EndBatch()
        {
            suspendTracking = false;
            RefreshCounts();
        }

        /// <summary>按各行文案重算"每门语言还差几条没填"，语言条上的徽标读这个。</summary>
        public void RefreshLanguageStats()
        {
            foreach (ClangLanguageViewModel lang in Languages)
            {
                if (string.IsNullOrEmpty(lang.Code))
                {
                    lang.MissingCount = 0;
                    continue;
                }

                lang.MissingCount = Rows.Count(r => string.IsNullOrWhiteSpace(r[lang.Code]));
            }
        }

        void RefreshCounts()
        {
            RefreshLanguageStats();
            OnPropertyChanged(nameof(RowCount));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(EnabledLanguageCount));
        }

        void Rows_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
            {
                foreach (ClangRowViewModel row in e.OldItems)
                    row.PropertyChanged -= Row_PropertyChanged;
            }

            if (e.NewItems != null)
            {
                foreach (ClangRowViewModel row in e.NewItems)
                    row.PropertyChanged += Row_PropertyChanged;
            }

            if (suspendTracking) return;
            RefreshCounts();
        }

        // 表格里直接改单元格也算改动：没有这一条，编辑完文案 Ctrl+S 会被 VS 当成"没脏、不用存"。
        void Row_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (suspendTracking) return;
            IsDirty = true;
            RefreshLanguageStats();
        }

        void Languages_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
            {
                foreach (ClangLanguageViewModel lang in e.OldItems)
                    lang.PropertyChanged -= Language_PropertyChanged;
            }

            if (e.NewItems != null)
            {
                foreach (ClangLanguageViewModel lang in e.NewItems)
                    lang.PropertyChanged += Language_PropertyChanged;
            }

            if (suspendTracking) return;
            RefreshCounts();
        }

        void Language_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            // MissingCount 是我们自己算出来的派生量，别让它反过来把文档标成已修改。
            if (suspendTracking
                || e.PropertyName == nameof(ClangLanguageViewModel.MissingCount)
                || e.PropertyName == nameof(ClangLanguageViewModel.HasMissing)
                || e.PropertyName == nameof(ClangLanguageViewModel.Label))
                return;

            IsDirty = true;
            OnPropertyChanged(nameof(EnabledLanguageCount));
        }
    }
}
