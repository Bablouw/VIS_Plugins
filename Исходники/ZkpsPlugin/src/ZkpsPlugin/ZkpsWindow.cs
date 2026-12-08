using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;
using WpfColor = System.Windows.Media.Color;

namespace ZkpsPlugin
{
    internal sealed class ZkpsWindow : Window
    {
        private readonly IList<LinkChoice> _links;
        private readonly ComboBox _linkBox;
        private readonly ComboBox _lineStyleBox;
        private readonly ComboBox _tagBox;
        private readonly TextBox _prefixBox;
        private readonly TextBox _sectionBox;
        private readonly TextBox _floorBox;
        private readonly TextBox _numberBox;
        private readonly TextBox _offsetBox;
        private readonly TextBox _minimumBox;
        private readonly RadioButton _outwardRadio;
        private readonly RadioButton _inwardRadio;
        private readonly TextBlock _selectionSummary;
        private readonly Button _installButton;
        private List<ElementId> _roomIds = new List<ElementId>();

        public ZkpsSettings Settings { get; private set; }
        public ZkpsDialogState State { get; private set; }
        public bool SelectRoomsRequested { get; private set; }

        public ZkpsWindow(IList<LinkChoice> links, IList<LineStyleChoice> lineStyles,
            IList<TagChoice> tags, ZkpsDialogState state)
        {
            _links = links;
            Title = "Создание ЗКПС";
            Width = 510;
            Height = 630;
            MinWidth = 470;
            MinHeight = 590;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            Background = new SolidColorBrush(WpfColor.FromRgb(247, 247, 247));
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;

            var root = new Grid { Margin = new Thickness(18) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var title = new TextBlock
            {
                Text = "Создание ЗКПС",
                FontSize = 21,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(25, 68, 53)),
                Margin = new Thickness(0, 0, 0, 14)
            };
            root.Children.Add(title);

            var body = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Grid.SetRow(body, 1);
            var form = new StackPanel();
            body.Content = form;
            root.Children.Add(body);

            _linkBox = AddCombo(form, "Выбор связанного файла:", links);
            _lineStyleBox = AddCombo(form, "Выбор типа линии контура ЗКПС:", lineStyles);
            _tagBox = AddCombo(form, "Выбор марки ЗКПС:", tags);

            var numberGroup = CreateGroup("Номер ЗКПС");
            var numberGrid = new Grid();
            numberGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            numberGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            numberGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            numberGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _prefixBox = AddLabeledText(numberGrid, 0, "Префикс", string.Empty);
            _sectionBox = AddLabeledText(numberGrid, 1, "Секция", "1");
            _floorBox = AddLabeledText(numberGrid, 2, "Этаж", "1");
            _numberBox = AddLabeledText(numberGrid, 3, "На этаже", "1");
            numberGroup.Content = numberGrid;
            form.Children.Add(numberGroup);

            var contourGroup = CreateGroup("Параметры контура");
            var contourGrid = new Grid();
            contourGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            contourGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _offsetBox = AddLabeledText(contourGrid, 0, "Отступ контура, мм", "200");
            _minimumBox = AddLabeledText(contourGrid, 1, "Мин. длина отрезков, мм", "100");

            var radios = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            _outwardRadio = new RadioButton { Content = "Наружу", IsChecked = true, Margin = new Thickness(0, 0, 26, 0) };
            _inwardRadio = new RadioButton { Content = "Внутрь" };
            radios.Children.Add(_outwardRadio);
            radios.Children.Add(_inwardRadio);
            Grid.SetRow(radios, 1);
            Grid.SetColumnSpan(radios, 2);
            contourGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contourGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contourGrid.Children.Add(radios);
            contourGroup.Content = contourGrid;
            form.Children.Add(contourGroup);

            var footer = new Grid { Margin = new Thickness(0, 16, 0, 0) };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _selectionSummary = new TextBlock
            {
                Text = "Выбрано помещений: 0 шт.   Общая площадь: 0 м²",
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            footer.Children.Add(_selectionSummary);

            var selectButton = CreateButton("Выбрать помещения", false);
            selectButton.Click += SelectRooms;
            Grid.SetColumn(selectButton, 1);
            footer.Children.Add(selectButton);

            _installButton = CreateButton("Установить ЗКПС", true);
            _installButton.IsEnabled = false;
            _installButton.Click += Accept;
            Grid.SetColumn(_installButton, 2);
            footer.Children.Add(_installButton);
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            Content = root;
            RestoreState(state ?? new ZkpsDialogState());
            _linkBox.SelectionChanged += LinkChanged;
            UpdateSelectionSummary();
        }

        private static ComboBox AddCombo(Panel panel, string label, System.Collections.IEnumerable source)
        {
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) });
            var box = new ComboBox
            {
                ItemsSource = source,
                SelectedIndex = 0,
                MinHeight = 32,
                Padding = new Thickness(6, 3, 6, 3),
                Margin = new Thickness(0, 0, 0, 12)
            };
            panel.Children.Add(box);
            return box;
        }

        private static GroupBox CreateGroup(string header) => new GroupBox
        {
            Header = header,
            Padding = new Thickness(10),
            Margin = new Thickness(0, 2, 0, 12),
            BorderBrush = new SolidColorBrush(WpfColor.FromRgb(190, 196, 193))
        };

        private static TextBox AddLabeledText(Grid grid, int column, string label, string value)
        {
            var panel = new StackPanel { Margin = new Thickness(column == 0 ? 0 : 5, 0, column == 3 ? 0 : 5, 0) };
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4), TextWrapping = TextWrapping.Wrap });
            var box = new TextBox { Text = value, MinHeight = 30, Padding = new Thickness(6, 4, 6, 4) };
            panel.Children.Add(box);
            Grid.SetColumn(panel, column);
            grid.Children.Add(panel);
            return box;
        }

        private static Button CreateButton(string text, bool primary)
        {
            var button = new Button
            {
                Content = text,
                MinWidth = 130,
                Height = 38,
                Padding = new Thickness(12, 4, 12, 4),
                Margin = new Thickness(10, 0, 0, 0),
                FontWeight = FontWeights.SemiBold,
                Style = CreateActionButtonStyle()
            };
            return button;
        }

        private static Style CreateActionButtonStyle()
        {
            var style = new Style(typeof(Button));
            style.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(WpfColor.FromRgb(226, 126, 38))));
            style.Setters.Add(new Setter(ForegroundProperty, Brushes.White));
            style.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0)));
            style.Setters.Add(new Setter(CursorProperty, Cursors.Hand));

            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
            border.SetValue(Border.EffectProperty, new DropShadowEffect
            {
                BlurRadius = 5,
                ShadowDepth = 1,
                Opacity = 0.22,
                Color = Colors.Black
            });
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(content);
            style.Setters.Add(new Setter(TemplateProperty, new ControlTemplate(typeof(Button)) { VisualTree = border }));

            var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(WpfColor.FromRgb(197, 99, 20))));
            style.Triggers.Add(hover);
            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(WpfColor.FromRgb(163, 73, 10))));
            style.Triggers.Add(pressed);
            var disabled = new Trigger { Property = IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(WpfColor.FromRgb(194, 172, 153))));
            disabled.Setters.Add(new Setter(ForegroundProperty, new SolidColorBrush(WpfColor.FromRgb(239, 234, 230))));
            disabled.Setters.Add(new Setter(CursorProperty, Cursors.Arrow));
            style.Triggers.Add(disabled);
            return style;
        }

        private void LinkChanged(object sender, SelectionChangedEventArgs e)
        {
            _roomIds.Clear();
            UpdateSelectionSummary();
        }

        private void SelectRooms(object sender, RoutedEventArgs e)
        {
            if (!(_linkBox.SelectedItem is LinkChoice selectedLink) || selectedLink.Instance?.GetLinkDocument() == null)
            {
                MessageBox.Show(this, "Выберите загруженный связанный файл.", "ЗКПС", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            State = CaptureState();
            SelectRoomsRequested = true;
            DialogResult = true;
        }

        private void RestoreState(ZkpsDialogState state)
        {
            if (state.Link != null)
                _linkBox.SelectedItem = _links.FirstOrDefault(x => RevitId.Value(x.Instance.Id) == RevitId.Value(state.Link.Id));
            if (state.LineStyle != null)
                _lineStyleBox.SelectedItem = _lineStyleBox.Items.Cast<LineStyleChoice>()
                    .FirstOrDefault(x => RevitId.Value(x.Style.Id) == RevitId.Value(state.LineStyle.Id));
            if (state.TagSymbol != null)
                _tagBox.SelectedItem = _tagBox.Items.Cast<TagChoice>()
                    .FirstOrDefault(x => RevitId.Value(x.Symbol.Id) == RevitId.Value(state.TagSymbol.Id));

            _prefixBox.Text = state.PrefixText ?? string.Empty;
            _sectionBox.Text = state.SectionText ?? "1";
            _floorBox.Text = state.FloorText ?? "1";
            _numberBox.Text = state.NumberText ?? "1";
            _offsetBox.Text = state.OffsetText ?? "200";
            _minimumBox.Text = state.MinimumText ?? "100";
            _outwardRadio.IsChecked = state.OffsetOutward;
            _inwardRadio.IsChecked = !state.OffsetOutward;
            _roomIds = state.RoomIds == null ? new List<ElementId>() : new List<ElementId>(state.RoomIds);
        }

        private ZkpsDialogState CaptureState()
        {
            return new ZkpsDialogState
            {
                Link = (_linkBox.SelectedItem as LinkChoice)?.Instance,
                LineStyle = (_lineStyleBox.SelectedItem as LineStyleChoice)?.Style,
                TagSymbol = (_tagBox.SelectedItem as TagChoice)?.Symbol,
                RoomIds = new List<ElementId>(_roomIds),
                PrefixText = _prefixBox.Text,
                SectionText = _sectionBox.Text,
                FloorText = _floorBox.Text,
                NumberText = _numberBox.Text,
                OffsetText = _offsetBox.Text,
                MinimumText = _minimumBox.Text,
                OffsetOutward = _outwardRadio.IsChecked == true
            };
        }

        private void UpdateSelectionSummary()
        {
            double area = 0;
            if (_linkBox.SelectedItem is LinkChoice link)
            {
                Document document = link.Instance?.GetLinkDocument();
                if (document != null)
                    area = _roomIds.Select(id => document.GetElement(id) as Room).Where(x => x != null).Sum(x => x.Area) * 0.09290304;
            }
            _selectionSummary.Text = "Выбрано помещений: " + _roomIds.Count + " шт.   Общая площадь: " + area.ToString("0.##", CultureInfo.CurrentCulture) + " м²";
            _installButton.IsEnabled = _roomIds.Count > 0;
        }

        private void Accept(object sender, RoutedEventArgs e)
        {
            if (!TryReadPositiveInteger(_sectionBox, "номер секции", out int section) ||
                !TryReadInteger(_floorBox, "номер этажа", out int floor) ||
                !TryReadPositiveInteger(_numberBox, "номер на этаже", out int number) ||
                !TryReadNonNegativeDouble(_offsetBox, "отступ контура", out double offset) ||
                !TryReadNonNegativeDouble(_minimumBox, "минимальную длину отрезков", out double minimum))
                return;

            Settings = new ZkpsSettings
            {
                Link = ((LinkChoice)_linkBox.SelectedItem).Instance,
                LineStyle = ((LineStyleChoice)_lineStyleBox.SelectedItem).Style,
                TagSymbol = ((TagChoice)_tagBox.SelectedItem).Symbol,
                RoomIds = new List<ElementId>(_roomIds),
                Prefix = _prefixBox.Text,
                Section = section,
                Floor = floor,
                NumberOnFloor = number,
                OffsetMillimeters = offset,
                OffsetOutward = _outwardRadio.IsChecked == true,
                MinimumSegmentMillimeters = minimum
            };
            State = CaptureState();
            DialogResult = true;
        }

        private bool TryReadPositiveInteger(TextBox box, string name, out int value)
        {
            if (int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value) && value > 0)
                return true;
            MessageBox.Show(this, "Введите " + name + " целым положительным числом.", "ЗКПС", MessageBoxButton.OK, MessageBoxImage.Warning);
            box.Focus();
            return false;
        }

        private bool TryReadInteger(TextBox box, string name, out int value)
        {
            if (int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value))
                return true;
            MessageBox.Show(this, "Введите " + name + " целым числом.", "ЗКПС", MessageBoxButton.OK, MessageBoxImage.Warning);
            box.Focus();
            return false;
        }

        private bool TryReadNonNegativeDouble(TextBox box, string name, out double value)
        {
            string text = (box.Text ?? string.Empty).Replace('.', ',');
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && value >= 0)
                return true;
            MessageBox.Show(this, "Введите " + name + " неотрицательным числом.", "ЗКПС", MessageBoxButton.OK, MessageBoxImage.Warning);
            box.Focus();
            return false;
        }
    }
}
