using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NonModeled
{
    internal sealed class ScheduleQuantityDialog : Window
    {
        private readonly ComboBox source = new ComboBox { DisplayMemberPath = nameof(ScheduleQuantitySource.Label), MinWidth = 480 };
        private readonly ComboBox parameter = new ComboBox { DisplayMemberPath = nameof(ScheduleQuantityOption.Label) };
        private readonly TextBox coefficient = new TextBox { Text = "1", Width = 95, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBlock preview = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 650, Margin = new Thickness(0, 8, 0, 0) };
        private readonly Button accept = new Button { Content = "Использовать расчёт", IsDefault = true, Padding = new Thickness(8, 3, 8, 3) };
        private readonly Dictionary<ScheduleQuantitySource, List<ScheduleQuantityOption>> options = new Dictionary<ScheduleQuantitySource, List<ScheduleQuantityOption>>();
        private readonly Dictionary<ScheduleQuantityOption, decimal> totals = new Dictionary<ScheduleQuantityOption, decimal>();
        private readonly Func<ScheduleQuantitySource, ScheduleQuantityOption, decimal> getTotal;
        private string sourceError;

        public ScheduleQuantityRule Rule { get; private set; }
        public decimal Quantity { get; private set; }
        public string Summary { get; private set; }

        public ScheduleQuantityDialog(Window owner, List<ScheduleQuantitySource> sources, ScheduleQuantityRule current,
            Func<ScheduleQuantitySource, List<ScheduleQuantityOption>> getOptions,
            Func<ScheduleQuantitySource, ScheduleQuantityOption, decimal> getTotal)
        {
            this.getTotal = getTotal;
            Owner = owner;
            Title = "Расчёт количества";
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var form = new StackPanel { Margin = new Thickness(12), Width = 650 };
            AddField(form, "Строка-источник", source);
            AddField(form, "Параметр", parameter);
            AddField(form, "Коэффициент", coefficient);
            form.Children.Add(preview);
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0)
            };
            if (current != null)
            {
                var manual = new Button { Content = "Вводить вручную", Margin = new Thickness(0, 0, 10, 0), Padding = new Thickness(8, 3, 8, 3) };
                manual.Click += (_, __) => { Rule = null; DialogResult = true; };
                buttons.Children.Add(manual);
                coefficient.Text = Numbers.Write(current.Coefficient);
            }
            buttons.Children.Add(accept);
            buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(8, 3, 8, 3) });
            form.Children.Add(buttons);
            Content = form;

            source.SelectionChanged += (_, __) =>
            {
                sourceError = null;
                if (source.SelectedItem is ScheduleQuantitySource selected)
                {
                    try
                    {
                        if (!options.TryGetValue(selected, out var available))
                            options.Add(selected, available = getOptions(selected));
                        parameter.ItemsSource = available;
                        parameter.SelectedItem = current != null && current.SourceType == selected.Type && current.SourceGroup == selected.Group
                            ? available.FirstOrDefault(option => QuantityParameter.Key(option.Parameter) == QuantityParameter.Key(current.Parameter) &&
                                option.Unit == current.Unit) ?? available.FirstOrDefault()
                            : available.FirstOrDefault();
                    }
                    catch (Exception error) { sourceError = error.Message; parameter.ItemsSource = null; }
                }
                else parameter.ItemsSource = null;
                UpdatePreview();
            };
            parameter.SelectionChanged += (_, __) => UpdatePreview();
            coefficient.TextChanged += (_, __) => UpdatePreview();
            accept.Click += (_, __) => { if (UpdatePreview()) DialogResult = true; };
            source.ItemsSource = sources;
            if (current != null)
                source.SelectedItem = sources.FirstOrDefault(item => item.Type == current.SourceType && item.Group == current.SourceGroup);
            UpdatePreview();
        }

        private bool UpdatePreview()
        {
            Rule = null;
            accept.IsEnabled = false;
            preview.Foreground = Brushes.DarkSlateGray;
            if (!(source.SelectedItem is ScheduleQuantitySource selected))
                preview.Text = "Выберите строку из этой спецификации.";
            else if (!(parameter.SelectedItem is ScheduleQuantityOption option))
            {
                preview.Foreground = Brushes.DarkRed;
                preview.Text = sourceError ?? "У элементов источника нет заполненного числового параметра.";
            }
            else if (!Numbers.Read(coefficient.Text, out decimal factor) || factor < 0)
            {
                preview.Foreground = Brushes.DarkRed;
                preview.Text = "Введите неотрицательный коэффициент.";
            }
            else
            {
                try
                {
                    if (!totals.TryGetValue(option, out decimal total))
                        totals.Add(option, total = getTotal(selected, option));
                    Quantity = ScheduleQuantityRule.Calculate(total, factor);
                    Rule = new ScheduleQuantityRule
                    {
                        SourceType = selected.Type, SourceGroup = selected.Group, SourceLabel = selected.Label,
                        Parameter = option.Parameter, Unit = option.Unit, Coefficient = factor
                    };
                    string unit = string.IsNullOrEmpty(option.UnitLabel) ? "" : " " + option.UnitLabel;
                    Summary = $"{decimal.Round(total, 6)}{unit} × {factor} → {Numbers.Write(Quantity)}";
                    preview.Text = $"В расчёте элементов: {selected.Count}. {Summary}";
                    accept.IsEnabled = true;
                    return true;
                }
                catch (OverflowException)
                {
                    preview.Foreground = Brushes.DarkRed;
                    preview.Text = "Рассчитанное количество превышает допустимое значение.";
                }
                catch (InvalidOperationException error)
                {
                    preview.Foreground = Brushes.DarkRed;
                    preview.Text = error.Message;
                }
            }
            return false;
        }

        private static void AddField(Panel form, string caption, Control control)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(new TextBlock { Text = caption, Width = 130, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(control);
            form.Children.Add(row);
        }
    }
}
