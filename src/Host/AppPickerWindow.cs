using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Island
{
    /// <summary>
    /// 可视化「添加应用」窗口（参考 Daozai）：列出当前有可见窗口的应用（图标 + 名称 + 窗口标题），
    /// 支持搜索、多选、全部添加；已在名单里的应用置灰并标"已添加"。不用手找 exe。
    /// 结果通过 Selected 返回，DialogResult = true 表示确认。
    /// </summary>
    internal sealed class AppPickerWindow : Window
    {
        private sealed class AppRow
        {
            public string Path = "";
            public string Name = "";
            public string Title = "";
        }

        private readonly List<FullscreenApp> _current;
        private readonly List<AppRow> _rows = new List<AppRow>();
        private readonly TextBox _search = new TextBox();
        private readonly ListBox _list = new ListBox();
        private readonly TextBlock _empty = new TextBlock();
        private readonly Button _addBtn;
        private readonly Button _allBtn;

        /// <summary>确认后选中的应用（不含已在名单里的）。</summary>
        public List<FullscreenApp> Selected { get; private set; } = new List<FullscreenApp>();

        public AppPickerWindow(List<FullscreenApp> current, Window owner)
        {
            _current = current ?? new List<FullscreenApp>();
            Title = "添加应用";
            Width = 480;
            Height = 560;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            if (owner != null) Owner = owner;
            Background = Brushes.White;

            var grid = new Grid { Margin = new Thickness(20, 16, 20, 16) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new StackPanel();
            head.Children.Add(new TextBlock
            {
                Text = "添加应用",
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x22))
            });
            head.Children.Add(new TextBlock
            {
                Text = "选择正在运行的应用，添加后自动记住。",
                FontSize = 11.5,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x6B, 0x76))
            });
            Grid.SetRow(head, 0);
            grid.Children.Add(head);

            _search.Margin = new Thickness(0, 12, 0, 10);
            _search.Padding = new Thickness(8, 5, 8, 5);
            _search.FontSize = 12.5;
            _search.Text = "";
            _search.ToolTip = "搜索应用名或窗口标题";
            _search.TextChanged += (s, e) => Refilter();
            Grid.SetRow(_search, 1);
            grid.Children.Add(_search);

            _list.SelectionMode = SelectionMode.Extended;
            _list.BorderThickness = new Thickness(1);
            _list.BorderBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0xE2, 0xE8));
            _list.SelectionChanged += (s, e) => UpdateButtons();
            _list.MouseDoubleClick += (s, e) => { if (_addBtn.IsEnabled) Confirm(false); };
            Grid.SetRow(_list, 2);
            grid.Children.Add(_list);

            _empty.Text = "没有找到正在运行的应用。先打开要添加的应用，再点「刷新列表」。";
            _empty.FontSize = 11.5;
            _empty.TextWrapping = TextWrapping.Wrap;
            _empty.Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x96));
            _empty.Margin = new Thickness(0, 8, 0, 0);
            _empty.Visibility = Visibility.Collapsed;
            Grid.SetRow(_empty, 2);
            grid.Children.Add(_empty);

            var foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var refresh = new Button
            {
                Content = "刷新列表",
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x2B, 0x6B, 0xFF)),
                FontSize = 12,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            refresh.Click += (s, e) => Reload();
            DockPanel.SetDock(refresh, Dock.Left);
            foot.Children.Add(refresh);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = MakeButton("取消", false);
            cancel.Click += (s, e) => { DialogResult = false; Close(); };
            _allBtn = MakeButton("全部添加", false);
            _allBtn.Click += (s, e) => SelectAllEnabled();
            _addBtn = MakeButton("添加", true);
            _addBtn.Click += (s, e) => Confirm(false);
            buttons.Children.Add(cancel);
            buttons.Children.Add(_allBtn);
            buttons.Children.Add(_addBtn);
            foot.Children.Add(buttons);
            Grid.SetRow(foot, 3);
            grid.Children.Add(foot);

            Content = grid;
            Loaded += (s, e) => { Reload(); _search.Focus(); };
            UpdateButtons();
        }

        /// <summary>枚举当前有可见主窗口的进程，按 exe 路径去重。</summary>
        private void Reload()
        {
            _rows.Clear();
            string self = null;
            try { self = Environment.ProcessPath; } catch { }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    IntPtr h = p.MainWindowHandle;
                    if (h == IntPtr.Zero || !Native.IsVisible(h)) continue;
                    string cls = Native.ClassNameOf(h);
                    if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") continue;

                    string path = Native.ProcessImagePathOf(h);
                    if (string.IsNullOrEmpty(path)) continue;
                    if (!string.IsNullOrEmpty(self) && string.Equals(path, self, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!seen.Add(path)) continue;

                    string name = null;
                    try { name = FileVersionInfo.GetVersionInfo(path).FileDescription; } catch { }
                    if (string.IsNullOrWhiteSpace(name)) name = System.IO.Path.GetFileNameWithoutExtension(path);

                    _rows.Add(new AppRow { Path = path, Name = name.Trim(), Title = (p.MainWindowTitle ?? "").Trim() });
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            _rows.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            Refilter();
        }

        private bool IsAdded(string path)
        {
            foreach (var a in _current)
            {
                if (a != null && string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private void Refilter()
        {
            string q = (_search.Text ?? "").Trim();
            _list.Items.Clear();
            int shown = 0;
            foreach (var r in _rows)
            {
                if (q.Length > 0
                    && r.Name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) < 0
                    && r.Title.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) < 0
                    && r.Path.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                _list.Items.Add(BuildItem(r, IsAdded(r.Path)));
                shown++;
            }
            _empty.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateButtons();
        }

        private static ListBoxItem BuildItem(AppRow r, bool added)
        {
            var g = new Grid { Margin = new Thickness(4, 6, 4, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new Image
            {
                Width = 32,
                Height = 32,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Source = FileIcons.Icon(r.Path)
            };
            Grid.SetColumn(icon, 0);
            g.Children.Add(icon);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = r.Name,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = added ? Brushes.Gray : new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x22))
            });
            text.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(r.Title) ? r.Path : r.Title,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x96))
            });
            Grid.SetColumn(text, 1);
            g.Children.Add(text);

            if (added)
            {
                var tag = new TextBlock
                {
                    Text = "已添加",
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                    Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x96))
                };
                Grid.SetColumn(tag, 2);
                g.Children.Add(tag);
            }

            return new ListBoxItem
            {
                Content = g,
                Tag = r,
                IsEnabled = !added,
                Padding = new Thickness(8, 0, 8, 0),
                ToolTip = r.Path
            };
        }

        private void SelectAllEnabled()
        {
            _list.SelectedItems.Clear();
            foreach (var o in _list.Items)
            {
                var item = o as ListBoxItem;
                if (item != null && item.IsEnabled) _list.SelectedItems.Add(item);
            }
            Confirm(true);
        }

        private void UpdateButtons()
        {
            bool any = false;
            foreach (var o in _list.SelectedItems)
            {
                var item = o as ListBoxItem;
                if (item != null && item.IsEnabled) { any = true; break; }
            }
            if (_addBtn != null) _addBtn.IsEnabled = any;
            if (_allBtn != null) _allBtn.IsEnabled = _list.Items.Count > 0;
        }

        private void Confirm(bool all)
        {
            var picked = new List<FullscreenApp>();
            foreach (var o in _list.SelectedItems)
            {
                var item = o as ListBoxItem;
                var r = item == null ? null : item.Tag as AppRow;
                if (r == null || !item.IsEnabled) continue;
                picked.Add(new FullscreenApp { Path = r.Path, Name = r.Name });
            }
            if (picked.Count == 0) return;
            Selected = picked;
            DialogResult = true;
            Close();
        }

        private static Button MakeButton(string text, bool accent)
        {
            return new Button
            {
                Content = text,
                MinWidth = 76,
                Height = 30,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(12, 0, 12, 0),
                FontSize = 12.5,
                Background = accent ? new SolidColorBrush(Color.FromRgb(0x2B, 0x6B, 0xFF)) : new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xEC)),
                Foreground = accent ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x32)),
                BorderThickness = new Thickness(0)
            };
        }
    }
}
