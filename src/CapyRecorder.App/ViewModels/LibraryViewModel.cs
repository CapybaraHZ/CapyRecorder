using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using CapyRecorder.App.Infrastructure;
using CapyRecorder.App.Services;
using CapyRecorder.App.Views.Dialogs;

namespace CapyRecorder.App.ViewModels
{
    public sealed class LibraryViewModel : ObservableObject
    {
        private readonly INavigationHost _host;
        private readonly ILibraryGateway _library;
        private readonly List<VideoItem> _all = new();

        private string _searchText = string.Empty;
        private bool _sortDescending = true;
        private string _statusMessage = string.Empty;
        private string _errorMessage = string.Empty;

        public LibraryViewModel(INavigationHost host)
        {
            _host = host;
            _library = ServiceHub.Services.Library;

            Items = new ObservableCollection<VideoItem>();
            RefreshCommand = new RelayCommand(Refresh);
            PlayCommand = new RelayCommand<VideoItem>(item => Run(_library.Play(item), "打开失败"));
            OpenFolderCommand = new RelayCommand<VideoItem>(item => Run(_library.OpenFolder(item), "打开目录失败"));
            AuthorizeCommand = new AsyncRelayCommand<VideoItem>(AuthorizeAsync, _ => true, ex => SetError("授权视频", ex));
            RevokeCommand = new AsyncRelayCommand<VideoItem>(RevokeAsync, _ => true, ex => SetError("撤销授权", ex));
            DeleteCommand = new RelayCommand<VideoItem>(Delete);
            ToggleSortCommand = new RelayCommand(() => SortDescending = !SortDescending);
            GoRecordCommand = new RelayCommand(() => _host.Navigate("record"));

            Refresh();
        }

        public ObservableCollection<VideoItem> Items { get; }
        public ICommand RefreshCommand { get; }
        public ICommand PlayCommand { get; }
        public ICommand OpenFolderCommand { get; }
        public ICommand AuthorizeCommand { get; }
        public ICommand RevokeCommand { get; }
        public ICommand DeleteCommand { get; }
        public ICommand ToggleSortCommand { get; }
        public ICommand GoRecordCommand { get; }

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value)) ApplyView();
            }
        }

        public bool SortDescending
        {
            get => _sortDescending;
            set
            {
                if (SetProperty(ref _sortDescending, value))
                {
                    Raise(nameof(SortLabel));
                    ApplyView();
                }
            }
        }

        public string SortLabel => SortDescending ? "按时间：最新在前" : "按时间：最早在前";

        public bool IsEmpty => Items.Count == 0;
        public string CountText => Items.Count == 0 ? "暂无录像" : $"共 {Items.Count} 条";

        public string StatusMessage
        {
            get => _statusMessage;
            private set { if (SetProperty(ref _statusMessage, value)) OnPropertyChanged(nameof(HasStatus)); }
        }

        public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);

        public string ErrorMessage
        {
            get => _errorMessage;
            private set { if (SetProperty(ref _errorMessage, value)) OnPropertyChanged(nameof(HasError)); }
        }

        public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

        public string EmptyHint =>
            string.IsNullOrWhiteSpace(SearchText)
                ? "还没有录像。回到「录制」页开始第一段录制，完成后会自动出现在这里。"
                : "没有匹配的录像，试试清空搜索条件。";

        public void Refresh()
        {
            ErrorMessage = string.Empty;
            try
            {
                _all.Clear();
                _all.AddRange(_library.Load());
                ApplyView();
                if (!string.IsNullOrEmpty(_library.LastErrorCode))
                    ErrorMessage = $"录像清单读取异常（{_library.LastErrorCode}），已按可用内容展示。";
            }
            catch (Exception ex)
            {
                SetError("读取媒体库", ex);
            }
        }

        private void ApplyView()
        {
            var query = _all.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(SearchText))
            {
                var q = SearchText.Trim();
                query = query.Where(v =>
                    (v.Title ?? string.Empty).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    (v.PrimaryFile ?? string.Empty).Contains(q, StringComparison.OrdinalIgnoreCase));
            }
            query = SortDescending
                ? query.OrderByDescending(v => v.StartedAtLocal)
                : query.OrderBy(v => v.StartedAtLocal);

            Items.Clear();
            foreach (var item in query) Items.Add(item);
            Raise(nameof(IsEmpty), nameof(CountText), nameof(EmptyHint));
        }

        private void Run(LibraryActionResult result, string fallbackTitle)
        {
            if (result == null) return;
            if (result.Ok)
            {
                StatusMessage = string.IsNullOrEmpty(result.Message) ? string.Empty : result.Message;
                ErrorMessage = string.Empty;
                return;
            }
            ErrorMessage = $"{fallbackTitle}：{result.Message}" + (string.IsNullOrEmpty(result.Detail) ? string.Empty : $"（{result.Detail}）");
        }

        private async Task AuthorizeAsync(VideoItem item)
        {
            if (item == null) return;
            await Task.Yield();
            try
            {
                var result = _library.SetAuthorized(item, true);
                if (result.Ok)
                {
                    var path = string.IsNullOrEmpty(result.Detail) ? "录像目录" : result.Detail;
                    System.Windows.Clipboard.SetText(path);
                    Dialogs.Info("授权包已生成",
                        "已生成 auth.json 授权包（路径已复制到剪贴板）：\n" + path +
                        "\n\n请你自行把授权包（auth.json + 视频文件）发给客服；本软件不会自动上传。\n" +
                        "已发送出去的副本无法召回，撤销授权只对本机生效。");
                    Refresh();
                }
                else
                {
                    ErrorMessage = result.Message + (string.IsNullOrEmpty(result.Detail) ? string.Empty : $"（{result.Detail}）");
                    OnPropertyChanged(nameof(ErrorMessage));
                }
            }
            catch (Exception ex)
            {
                SetError("授权视频", ex);
            }
        }

        private async Task RevokeAsync(VideoItem item)
        {
            if (item == null) return;
            if (!Dialogs.Confirm("撤销授权", "撤销后本机删除 auth.json，后续不再导出该录像。\n已经发给客服的副本无法召回。\n\n确定撤销吗？", "撤销"))
                return;
            await Task.Yield();
            try
            {
                var result = _library.SetAuthorized(item, false);
                if (result.Ok)
                {
                    StatusMessage = "已撤销该录像的本机授权标记";
                    Refresh();
                }
                else
                {
                    ErrorMessage = result.Message + (string.IsNullOrEmpty(result.Detail) ? string.Empty : $"（{result.Detail}）");
                }
            }
            catch (Exception ex)
            {
                SetError("撤销授权", ex);
            }
        }

        private void Delete(VideoItem item)
        {
            if (item == null) return;
            var extra = item.IsMultiSegment ? $"\n\n该录像包含 {item.FileCount} 个分段文件，会一起删除。" : string.Empty;
            if (!Dialogs.Danger("删除录像", $"确定删除「{item.Title}」？\n文件将从磁盘移除，无法恢复。{extra}", "删除"))
                return;
            try
            {
                var result = _library.Delete(item);
                Run(result, "删除失败");
                Refresh();
                StatusMessage = result?.Ok == true ? result.Message : StatusMessage;
            }
            catch (Exception ex)
            {
                SetError("删除录像", ex);
            }
        }

        private void SetError(string context, Exception ex)
        {
            UiLog.Error("Library." + context, ex);
            ErrorMessage = context + "失败：" + ex.Message;
        }
    }

    /// <summary>带参数的命令（列表行操作）。</summary>
    public sealed class RelayCommand<T> : ICommand
    {
        private readonly Action<T> _execute;
        private readonly Func<T, bool> _canExecute;

        public RelayCommand(Action<T> execute, Func<T, bool> canExecute = null)
        {
            _execute = execute;
            _canExecute = canExecute;
        }

        public event EventHandler CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object parameter) => _canExecute?.Invoke(Cast(parameter)) ?? true;

        public void Execute(object parameter) => _execute(Cast(parameter));

        private static T Cast(object parameter)
        {
            if (parameter is T t) return t;
            return default;
        }
    }

    public sealed class AsyncRelayCommand<T> : ICommand
    {
        private readonly Func<T, Task> _execute;
        private readonly Func<T, bool> _canExecute;
        private readonly Action<Exception> _onError;
        private bool _busy;

        public AsyncRelayCommand(Func<T, Task> execute, Func<T, bool> canExecute = null, Action<Exception> onError = null)
        {
            _execute = execute;
            _canExecute = canExecute;
            _onError = onError;
        }

        public event EventHandler CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object parameter) => !_busy && (_canExecute?.Invoke(Cast(parameter)) ?? true);

        public async void Execute(object parameter)
        {
            if (_busy) return;
            _busy = true;
            CommandManager.InvalidateRequerySuggested();
            try { await _execute(Cast(parameter)); }
            catch (Exception ex) { _onError?.Invoke(ex); }
            finally
            {
                _busy = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private static T Cast(object parameter) => parameter is T t ? t : default;
    }
}
