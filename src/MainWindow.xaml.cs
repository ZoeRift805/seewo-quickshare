using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace SeewoShare;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<FileItemViewModel> _items = new();
    private readonly SeewoUploader _uploader = new();
    private CancellationTokenSource? _cts;
    private string _lastLink = "";

    public MainWindow()
    {
        InitializeComponent();
        FileList.ItemsSource = _items;
        _items.CollectionChanged += (_, _) => UpdateEmptyHint();
        UpdateEmptyHint();
        UpdateResultPanel();
    }

    private void UpdateEmptyHint()
    {
        EmptyHint.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- 添加文件 ----------

    private void AddButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择要分享的文件",
            Multiselect = true,
            Filter = "常见课件与文档|*.pptx;*.ppt;*.pdf;*.docx;*.doc;*.xlsx;*.xls;*.edc;*.enbx;*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.mp4;*.mp3;*.zip|所有文件|*.*"
        };
        if (dialog.ShowDialog(this) == true)
            AddPaths(dialog.FileNames);
    }

    private void AddFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择文件夹（会递归添加其中的文件）" };
        if (dialog.ShowDialog(this) != true) return;

        var files = Directory.EnumerateFiles(dialog.FolderName, "*", SearchOption.AllDirectories)
            .Where(f => !IsIgnored(f))
            .ToArray();
        if (files.Length == 0)
        {
            MessageBox.Show(this, "该文件夹里没有可分享的文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        AddPaths(files);
    }

    private static bool IsIgnored(string path)
    {
        var name = Path.GetFileName(path);
        return name.StartsWith("~$", StringComparison.Ordinal) || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase);
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        var existing = new HashSet<string>(_items.Select(i => i.FilePath), StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (!File.Exists(path) || IsIgnored(path) || !existing.Add(path)) continue;
            _items.Add(new FileItemViewModel(path));
        }
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null) return;
        _items.Clear();
        UpdateResultPanel();
        OverallProgress.Value = 0;
        StatusText.Text = "准备就绪";
    }

    // ---------- 拖拽 ----------

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;

        var files = new List<string>();
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
                files.AddRange(Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Where(f => !IsIgnored(f)));
            else if (File.Exists(p))
                files.Add(p);
        }
        AddPaths(files);
    }

    // ---------- 上传 ----------

    private async void UploadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null) return;
        if (_items.Count == 0)
        {
            MessageBox.Show(this, "请先添加要分享的文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _cts = new CancellationTokenSource();
        SetBusy(true);
        OverallProgress.Value = 0;

        var links = new List<string>();
        int done = 0;

        try
        {
            foreach (var item in _items)
            {
                _cts.Token.ThrowIfCancellationRequested();
                item.StatusText = "上传中…";
                item.StatusBrush = Brushes.DodgerBlue;
                StatusText.Text = $"正在上传 {item.FileName}（{done + 1}/{_items.Count}）";

                try
                {
                    var progress = new Progress<double>(p =>
                    {
                        OverallProgress.Value = (done + p) / _items.Count * 100;
                    });

                    var result = await _uploader.UploadAsync(item.FilePath, progress, _cts.Token);
                    item.DownloadUrl = result.DownloadUrl;
                    item.StatusText = "已完成 · 点击查看二维码";
                    item.StatusBrush = Brushes.SeaGreen;
                    links.Add(result.DownloadUrl);

                    // 当前选中的还没有链接（或没选中）时，自动跳到这个刚完成的文件；
                    // 用户已选中某个有链接的文件则不打扰
                    if (FileList.SelectedItem is not FileItemViewModel sel || string.IsNullOrEmpty(sel.DownloadUrl))
                        FileList.SelectedItem = item;
                }
                catch (OperationCanceledException)
                {
                    item.StatusText = "已取消";
                    item.StatusBrush = Brushes.Gray;
                    throw;
                }
                catch (Exception ex)
                {
                    item.StatusText = "失败：" + ex.Message;
                    item.StatusBrush = Brushes.Firebrick;
                }

                done++;
                OverallProgress.Value = (double)done / _items.Count * 100;
            }

            var successCount = links.Count;
            StatusText.Text = successCount == _items.Count
                ? $"全部完成，共 {successCount} 个文件，点击左侧文件查看对应链接与二维码"
                : $"完成 {successCount} / {_items.Count} 个文件，点击已完成的文件查看链接";

            if (links.Count == 0)
            {
                UpdateResultPanel();
            }
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "已取消";
        }
        finally
        {
            SetBusy(false);
            _cts.Dispose();
            _cts = null;
        }
    }

    // ---------- 结果面板（跟随左侧选中项） ----------

    private void FileList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        => UpdateResultPanel();

    private void UpdateResultPanel()
    {
        if (FileList.SelectedItem is not FileItemViewModel item)
        {
            _lastLink = "";
            LinkBox.Text = HintText;
            QrImage.Source = null;
            return;
        }

        if (string.IsNullOrEmpty(item.DownloadUrl))
        {
            _lastLink = "";
            LinkBox.Text = $"「{item.FileName}」还没有上传成功，完成后这里会显示链接和二维码";
            QrImage.Source = null;
            return;
        }

        _lastLink = item.DownloadUrl;
        LinkBox.Text = _lastLink;
        ShowQr(_lastLink);
    }

    private const string HintText = "点击左侧任意文件，这里会显示对应的分享链接和二维码";

    private void SetBusy(bool busy)
    {
        AddButton.IsEnabled = !busy;
        AddFolderButton.IsEnabled = !busy;
        ClearButton.IsEnabled = !busy;
        UploadButton.IsEnabled = !busy;
        UploadButton.Content = busy ? "上传中…" : "开始上传并生成分享";
        Cursor = busy ? System.Windows.Input.Cursors.Wait : null;
    }

    // ---------- 二维码 ----------

    private void ShowQr(string text)
    {
        try
        {
            var modules = QrCodeGenerator.Encode(text);
            QrImage.Source = RenderQr(modules, 8);
        }
        catch
        {
            QrImage.Source = null;
        }
    }

    private static BitmapSource RenderQr(bool[,] modules, int scale)
    {
        int size = modules.GetLength(0);
        int quiet = 4;
        int pixels = (size + quiet * 2) * scale;

        var stride = pixels / 8;
        var buffer = new byte[pixels * stride]; // 全白

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if (!modules[y, x]) continue;
                int px0 = (x + quiet) * scale;
                int py0 = (y + quiet) * scale;
                for (int dy = 0; dy < scale; dy++)
                {
                    int rowOffset = (py0 + dy) * stride;
                    for (int dx = 0; dx < scale; dx++)
                    {
                        int px = px0 + dx;
                        buffer[rowOffset + (px >> 3)] |= (byte)(0x80 >> (px & 7));
                    }
                }
            }
        }

        var bmp = BitmapSource.Create(pixels, pixels, 96, 96,
            PixelFormats.BlackWhite, null, buffer, stride);
        bmp.Freeze();
        return bmp;
    }

    private void SaveQrButton_Click(object sender, RoutedEventArgs e)
    {
        if (QrImage.Source is not BitmapSource bmp)
        {
            MessageBox.Show(this, "还没有可保存的二维码。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "保存二维码",
            Filter = "PNG 图片|*.png",
            FileName = "share-qrcode.png"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(dialog.FileName);
            encoder.Save(fs);
            StatusText.Text = "二维码已保存：" + dialog.FileName;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "保存失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------- 结果操作 ----------

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastLink))
        {
            MessageBox.Show(this, "还没有生成分享链接。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            Clipboard.SetText(_lastLink);
            StatusText.Text = "链接已复制到剪贴板";
        }
        catch (Exception ex)
        {
            StatusText.Text = "复制失败：" + ex.Message;
        }
    }

    private void OpenButton_Click(object sender, RoutedEventArgs e)
    {
        var url = string.IsNullOrWhiteSpace(_lastLink) ? "" : _lastLink;
        if (string.IsNullOrEmpty(url))
        {
            MessageBox.Show(this, "还没有生成分享链接。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = "打开失败：" + ex.Message;
        }
    }
}

public sealed class FileItemViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private string _statusText = "等待上传";
    private Brush _statusBrush = Brushes.Gray;

    public FileItemViewModel(string path)
    {
        FilePath = path;
        FileName = Path.GetFileName(path);
        SizeText = FormatSize(new FileInfo(path).Length);
    }

    public string FilePath { get; }
    public string FileName { get; }
    public string SizeText { get; }

    private string? _downloadUrl;
    public string? DownloadUrl
    {
        get => _downloadUrl;
        set { _downloadUrl = value; OnPropertyChanged(nameof(DownloadUrl)); OnPropertyChanged(nameof(HasLink)); }
    }

    /// <summary>列表状态行的附加说明：上传成功后显示“点击查看二维码”。</summary>
    public bool HasLink => !string.IsNullOrEmpty(DownloadUrl);

    public string StatusText
    {
        get => _statusText;
        set { _statusText = value; OnPropertyChanged(nameof(StatusText)); }
    }

    public Brush StatusBrush
    {
        get => _statusBrush;
        set { _statusBrush = value; OnPropertyChanged(nameof(StatusBrush)); }
    }

    private static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB" };
        double value = bytes;
        int i = 0;
        while (value >= 1024 && i < units.Length - 1) { value /= 1024; i++; }
        return $"{value:0.#} {units[i]}";
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
}
