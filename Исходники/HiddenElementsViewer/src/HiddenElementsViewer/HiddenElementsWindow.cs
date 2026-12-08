using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Autodesk.Revit.DB;
using MediaColor = System.Windows.Media.Color;
using WpfGrid = System.Windows.Controls.Grid;

namespace HiddenElementsViewer
{
    internal sealed class HiddenElementsWindow : Window
    {
        private readonly HiddenElementNode _root;
        private readonly int _total;
        private readonly TextBlock _selectionText;
        private readonly Button _showButton;
        private bool _updatingChecks;

        internal HiddenElementsWindow(HiddenElementNode root, int total, string viewName, IntPtr owner)
        {
            _root = root;
            _total = total;

            Title = "Показать скрытые элементы";
            Width = 760;
            Height = 650;
            MinWidth = 560;
            MinHeight = 430;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResize;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 14;
            Background = new SolidColorBrush(MediaColor.FromRgb(245, 246, 248));
            new WindowInteropHelper(this).Owner = owner;

            var layout = new WpfGrid { Margin = new Thickness(12) };
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var viewCaption = new TextBlock
            {
                Text = "Активный вид: " + viewName,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(80, 86, 94)),
                Margin = new Thickness(2, 0, 2, 9),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            WpfGrid.SetRow(viewCaption, 0);
            layout.Children.Add(viewCaption);

            var tree = new TreeView
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(MediaColor.FromRgb(145, 151, 158)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 6, 7, 6)
            };
            VirtualizingStackPanel.SetIsVirtualizing(tree, true);
            VirtualizingStackPanel.SetVirtualizationMode(tree, VirtualizationMode.Recycling);
            tree.Items.Add(CreateTreeItem(root, 0));
            WpfGrid.SetRow(tree, 1);
            layout.Children.Add(tree);

            _selectionText = new TextBlock
            {
                Margin = new Thickness(2, 12, 2, 8),
                FontSize = 14
            };
            WpfGrid.SetRow(_selectionText, 2);
            layout.Children.Add(_selectionText);

            _showButton = new Button
            {
                Content = "Показать",
                Width = 230,
                Height = 42,
                HorizontalAlignment = HorizontalAlignment.Center,
                FontWeight = FontWeights.SemiBold,
                FontSize = 15,
                IsDefault = true,
                Margin = new Thickness(0, 0, 0, 2)
            };
            _showButton.Click += ShowButtonClick;
            WpfGrid.SetRow(_showButton, 3);
            layout.Children.Add(_showButton);

            Content = layout;
            PreviewKeyDown += OnPreviewKeyDown;
            RefreshSelectionState();
        }

        internal IReadOnlyList<ElementId> SelectedElementIds => _root.SelectedElementIds().ToList();

        internal void SetBusy(bool isBusy)
        {
            _showButton.IsEnabled = !isBusy && SelectedElementIds.Count > 0;
            _showButton.Content = isBusy ? "Показываю…" : "Показать";
        }

        private TreeViewItem CreateTreeItem(HiddenElementNode node, int level)
        {
            var checkBox = new CheckBox
            {
                Content = node.Text,
                IsThreeState = !node.IsLeaf,
                IsChecked = node.IsChecked,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(2),
                FontWeight = level <= 1 ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(29, 34, 40)),
                Tag = node
            };
            checkBox.Click += CheckBoxClick;
            node.CheckBox = checkBox;

            var item = new TreeViewItem
            {
                Header = checkBox,
                IsExpanded = level <= 2,
                Margin = new Thickness(0, 1, 0, 1)
            };
            foreach (HiddenElementNode child in node.Children)
                item.Items.Add(CreateTreeItem(child, level + 1));
            return item;
        }

        private void CheckBoxClick(object sender, RoutedEventArgs e)
        {
            if (_updatingChecks)
                return;

            var checkBox = (CheckBox)sender;
            var node = (HiddenElementNode)checkBox.Tag;
            try
            {
                _updatingChecks = true;
                node.SetChecked(checkBox.IsChecked == true);
            }
            finally
            {
                _updatingChecks = false;
            }
            RefreshSelectionState();
            e.Handled = true;
        }

        private void RefreshSelectionState()
        {
            int selected = _root.SelectedElementIds().Count();
            _selectionText.Text = $"Отмеченные элементы: {selected} / {_total}";
            _showButton.IsEnabled = selected > 0;
        }

        private void ShowButtonClick(object sender, RoutedEventArgs e)
        {
            IReadOnlyList<ElementId> selectedIds = SelectedElementIds;
            if (selectedIds.Count == 0)
                return;
            App.RequestUnhide(this, selectedIds);
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
                Close();
        }
    }
}
