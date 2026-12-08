using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NonModeled
{
    internal sealed class ScheduleSettingsDialog : Window
    {
        private readonly Dictionary<string, ComboBox> mappings = new Dictionary<string, ComboBox>();
        public ScheduleSettingsDialog(Window owner, ScheduleSettings settings, Action<ScheduleParameterMap> save)
        {
            Owner = owner;
            Title = "Настройки плагина";
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            var form = new StackPanel { Margin = new Thickness(12), Width = 580 };
            form.Children.Add(new TextBlock
            {
                Text = "Сопоставление сохраняется в вашем профиле Windows и используется во всех проектах.",
                Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap
            });
            form.Children.Add(new TextBlock
            {
                Text = "Параметры новых позиций", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 5)
            });
            foreach (var field in ScheduleParameterMap.Fields)
                AddMapping(form, settings, field.Key, field.Caption, field.Key != FreePosition.Name && field.Key != FreePosition.Quantity);
            form.Children.Add(new TextBlock
            {
                Text = "Параметры группировки", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 9, 0, 5)
            });
            foreach (var field in ScheduleParameterMap.GroupFields)
                AddMapping(form, settings, field.Key, field.Caption, false);
            var error = new TextBlock { Foreground = Brushes.DarkRed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            form.Children.Add(error);
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0)
            };
            var accept = new Button { Content = "Сохранить", IsDefault = true, MinWidth = 95 };
            buttons.Children.Add(accept);
            buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true, MinWidth = 95, Margin = new Thickness(8, 0, 0, 0) });
            form.Children.Add(buttons);
            Content = form;

            accept.Click += (_, __) =>
            {
                try
                {
                    var map = new ScheduleParameterMap();
                    foreach (var field in mappings)
                    {
                        var option = field.Value.SelectedItem as ScheduleParameterOption;
                        if (option?.Omit == true) map.Omitted.Add(field.Key);
                        else if (option?.Reference != null) map.Overrides.Add(field.Key, option.Reference);
                    }
                    save(map);
                    DialogResult = true;
                }
                catch (Exception exception) { error.Text = exception.Message; }
            };
        }

        private void AddMapping(Panel form, ScheduleSettings settings, string key, string caption, bool mayOmit)
        {
            var defaultOption = new ScheduleParameterOption { Caption = "По умолчанию · " + key };
            var options = new List<ScheduleParameterOption> { defaultOption };
            var omit = new ScheduleParameterOption { Caption = "Не заполнять", Omit = true };
            if (mayOmit) options.Add(omit);
            options.AddRange(settings.Options.Where(option => key != FreePosition.Quantity || option.CanHoldQuantity));
            var reference = settings.Map.Reference(key);
            var selected = mayOmit && !settings.Map.Includes(key) ? omit : reference == null ? defaultOption : settings.Match(reference);
            if (selected == null || !options.Contains(selected))
            {
                selected = new ScheduleParameterOption { Reference = reference, Caption = reference.Name + " (недоступен в этом проекте)" };
                options.Add(selected);
            }
            var picker = new ComboBox
            {
                ItemsSource = options, SelectedItem = selected, DisplayMemberPath = nameof(ScheduleParameterOption.Caption)
            };
            mappings.Add(key, picker);
            AddField(form, caption, picker);
        }

        private static void AddField(Panel form, string name, Control picker)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var label = new Label { Content = name, Target = picker, Width = 175, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0) };
            row.Children.Add(label);
            row.Children.Add(picker);
            form.Children.Add(row);
        }
    }
}
