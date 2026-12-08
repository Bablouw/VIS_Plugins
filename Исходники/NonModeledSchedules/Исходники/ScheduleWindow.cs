using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace NonModeled
{
    internal sealed class ScheduleWindow : Window
    {
        private readonly ProjectService project;
        private readonly ComboBox schedules = new ComboBox { MinWidth = 360, DisplayMemberPath = nameof(Choice.Label) };
        private readonly Button settings = new Button
        {
            Content = "Настройки", Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(8, 0, 0, 0)
        };
        private readonly Button addSection = new Button
        {
            Content = "+ Заголовок раздела", Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(8, 0, 0, 0)
        };
        private readonly Button save = new Button { Content = "Применить правки", Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(10, 0, 0, 0) };
        private readonly Button delete = new Button
        {
            Content = "Удалить позицию", Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(8, 0, 0, 0)
        };
        private readonly TextBlock note = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkSlateGray, VerticalAlignment = VerticalAlignment.Center };
        private readonly DataGrid table = new DataGrid
        {
            AutoGenerateColumns = false, CanUserSortColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            CanUserReorderColumns = false, EnableRowVirtualization = true, EnableColumnVirtualization = true, FontSize = 12,
            SelectionMode = DataGridSelectionMode.Single
        };
        private ScheduleSnapshot snapshot;
        private Choice displayedSchedule;
        private bool restoringSchedule;
        private bool refreshQueued;

        public ScheduleWindow(ProjectService project)
        {
            this.project = project;
            Title = "Спецификации Revit";
            Width = 1120;
            Height = 620;
            MinWidth = 740;
            MinHeight = 410;
            FontSize = 13;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var root = new DockPanel { Margin = new Thickness(12) };
            var top = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            top.Children.Add(new TextBlock { Text = "Спецификация", Margin = new Thickness(0, 0, 0, 4), FontWeight = FontWeights.SemiBold });
            var scheduleActions = new DockPanel();
            DockPanel.SetDock(settings, Dock.Right);
            scheduleActions.Children.Add(settings);
            DockPanel.SetDock(addSection, Dock.Right);
            ToolTipService.SetShowOnDisabled(addSection, true);
            scheduleActions.Children.Add(addSection);
            scheduleActions.Children.Add(schedules);
            top.Children.Add(scheduleActions);
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(save, Dock.Right);
            DockPanel.SetDock(delete, Dock.Right);
            bottom.Children.Add(save);
            bottom.Children.Add(delete);
            bottom.Children.Add(note);
            ToolTipService.SetShowOnDisabled(delete, true);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);
            root.Children.Add(table);
            Content = root;

            var rowStyle = new Style(typeof(DataGridRow));
            var groupStyle = new DataTrigger { Binding = new Binding(nameof(SchedulePreviewRow.IsGroup)), Value = true };
            groupStyle.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(225, 238, 245))));
            groupStyle.Setters.Add(new Setter(Control.TemplateProperty, SectionTemplate(false)));
            rowStyle.Triggers.Add(groupStyle);
            var parentGroupStyle = new DataTrigger { Binding = new Binding(nameof(SchedulePreviewRow.IsParentGroup)), Value = true };
            parentGroupStyle.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(204, 225, 238))));
            rowStyle.Triggers.Add(parentGroupStyle);
            var addStyle = new DataTrigger { Binding = new Binding(nameof(SchedulePreviewRow.IsAddRow)), Value = true };
            addStyle.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(245, 248, 250))));
            addStyle.Setters.Add(new Setter(Control.TemplateProperty, SectionTemplate(true)));
            rowStyle.Triggers.Add(addStyle);
            var editableStyle = new DataTrigger { Binding = new Binding(nameof(SchedulePreviewRow.CanEdit)), Value = true };
            editableStyle.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(232, 246, 230))));
            rowStyle.Triggers.Add(editableStyle);
            var quantityChanged = new DataTrigger { Binding = new Binding(nameof(SchedulePreviewRow.HasQuantityChange)), Value = true };
            quantityChanged.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 243, 191))));
            rowStyle.Triggers.Add(quantityChanged);
            quantityChanged.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(SchedulePreviewRow.QuantityDetails))));
            table.RowStyle = rowStyle;

            schedules.SelectionChanged += (_, __) => ChangeSchedule();
            table.SelectionChanged += (_, args) =>
            {
                if (args.OriginalSource != table) return;
                UpdateDeleteAction();
                if (!HasEdits() && snapshot?.AddError == null &&
                    table.SelectedItem is SchedulePreviewRow row && row.Group != null)
                    note.Text = row.Calculations.Count != 0 ? row.QuantityDetails :
                        CalculationSummary() ?? ("Раздел: " + row.Group.Caption + ". Для добавления нажмите «+» в конце раздела.");
            };
            table.BeginningEdit += (_, args) =>
            {
                args.Cancel = !(args.Row.Item is SchedulePreviewRow row) || !row.EditableColumns.ContainsKey(table.Columns.IndexOf(args.Column));
            };
            table.CellEditEnding += (_, __) => QueueEditUpdate();
            table.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, __) => QueueEditUpdate()), true);
            Closing += (_, args) =>
            {
                CommitTable();
                if (HasEdits() && !ConfirmDiscard()) args.Cancel = true;
            };
            save.Click += (_, __) => ApplyEdits();
            settings.Click += (_, __) => EditSettings();
            delete.Click += (_, __) => DeletePosition(() => MessageBox.Show(this, "Вы действительно хотите удалить элемент из проекта?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes);
            addSection.Click += (_, __) => AddPosition((table.SelectedItem as SchedulePreviewRow)?.Group ??
                snapshot?.Groups.FirstOrDefault(), true);
            var choices = project.Schedules();
            schedules.ItemsSource = choices;
            schedules.SelectedItem = choices.FirstOrDefault(choice => choice.Id == project.ActiveSchedule) ?? choices.FirstOrDefault();
            if (schedules.SelectedItem == null) RefreshPreview(null);
        }

        private ControlTemplate SectionTemplate(bool isAddRow)
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty, new Binding(nameof(Background))
                { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetValue(Border.PaddingProperty, new Thickness(8, 4, 8, 4));
            if (!isAddRow)
            {
                var label = new FrameworkElementFactory(typeof(TextBlock));
                label.SetBinding(TextBlock.TextProperty, new Binding(nameof(SchedulePreviewRow.Heading)));
                label.SetValue(FontWeightProperty, FontWeights.SemiBold);
                label.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
                label.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                border.AppendChild(label);
                return new ControlTemplate(typeof(DataGridRow)) { VisualTree = border };
            }
            var plus = new FrameworkElementFactory(typeof(Button));
            plus.SetValue(ContentControl.ContentProperty, "+");
            plus.SetValue(AutomationProperties.NameProperty, "Добавить позицию в раздел");
            plus.SetValue(ToolTipProperty, "Добавить позицию в этот раздел");
            plus.SetBinding(IsEnabledProperty, new Binding(nameof(SchedulePreviewRow.CanAdd)));
            plus.SetValue(WidthProperty, 25.0);
            plus.SetValue(HeightProperty, 23.0);
            plus.SetValue(FontSizeProperty, 15.0);
            plus.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
            plus.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((sender, _) =>
            {
                if (((Button)sender).DataContext is SchedulePreviewRow row && row.Group != null)
                    AddPosition(row.Group);
            }));
            border.AppendChild(plus);
            return new ControlTemplate(typeof(DataGridRow)) { VisualTree = border };
        }

        private bool HasEdits() => snapshot?.Rows.Any(row => row.HasEdits) == true;
        private bool HasCalculationChanges() => snapshot?.QuantityStatuses.Any(state => state.NeedsUpdate) == true;

        private void CommitTable()
        {
            table.CommitEdit(DataGridEditingUnit.Cell, true);
            table.CommitEdit(DataGridEditingUnit.Row, true);
        }

        private bool ConfirmDiscard() => MessageBox.Show(this, "Отбросить несохранённые правки спецификации?",
            Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

        private void ChangeSchedule()
        {
            if (restoringSchedule) return;
            CommitTable();
            if (HasEdits() && !ConfirmDiscard())
            {
                restoringSchedule = true;
                schedules.SelectedItem = displayedSchedule;
                restoringSchedule = false;
                return;
            }
            RefreshPreview(null);
        }

        private void UpdateActions()
        {
            bool pending = HasEdits();
            save.IsEnabled = pending || HasCalculationChanges();
            settings.IsEnabled = !pending && snapshot?.CanConfigure == true;
            UpdateDeleteAction();
            addSection.IsEnabled = !pending && snapshot?.SectionFields.Count > 0;
            addSection.ToolTip = pending ? "Сначала примените правки спецификации." : snapshot?.SectionError ??
                snapshot?.AddError ?? "Создать раздел спецификации и добавить в него первую позицию.";
            if (snapshot != null)
                foreach (var row in snapshot.Rows.Where(row => row.IsAddRow))
                    row.CanAdd = row.Group != null && snapshot.AddError == null && !pending;
        }

        private SchedulePreviewRow SelectedPosition()
        {
            var row = table.SelectedItem as SchedulePreviewRow;
            return displayedSchedule != null && row?.Group != null && !string.IsNullOrEmpty(row.PositionKey) &&
                snapshot?.Rows.Count(other => other.PositionKey == row.PositionKey) == 1 ? row : null;
        }

        private void UpdateDeleteAction()
        {
            delete.IsEnabled = SelectedPosition() != null;
            delete.ToolTip = delete.IsEnabled ? "Удалить выбранную немоделируемую позицию из проекта."
                : "Выберите отдельную позицию, добавленную через эту спецификацию.";
        }

        private const string Hint = "«+» в конце раздела добавляет позицию. Светло-зелёные строки доступны для редактирования.";

        private string CalculationSummary()
        {
            if (snapshot == null) return null;
            var messages = new List<string>();
            int pending = snapshot.QuantityStatuses.Count(state => state.NeedsUpdate);
            int errors = snapshot.QuantityStatuses.Count(state => state.Error != null);
            if (pending != 0) messages.Add($"Изменилось количество позиций: {pending}. Нажмите «Применить правки».");
            if (errors != 0) messages.Add($"Требуют проверки: {errors}.");
            return messages.Count == 0 ? null : string.Join(" ", messages);
        }

        private void QueueEditUpdate()
        {
            if (refreshQueued) return;
            refreshQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                refreshQueued = false;
                bool wasPending = save.IsEnabled;
                UpdateActions();
                if (HasEdits()) note.Text = "Есть несохранённые правки. Нажмите «Применить правки».";
                else if (wasPending) note.Text = CalculationSummary() ?? Hint;
            }));
        }

        private void RefreshPreview(string preferredGroup, ILookup<string, SchedulePreviewRow> pendingEdits = null)
        {
            table.Columns.Clear();
            table.ItemsSource = null;
            snapshot = null;
            displayedSchedule = schedules.SelectedItem as Choice;
            UpdateActions();
            if (!(schedules.SelectedItem is Choice selected))
            {
                note.Text = "В проекте нет доступных спецификаций.";
                return;
            }

            try
            {
                snapshot = project.ReadSchedule(selected.Id);
                if (pendingEdits != null)
                {
                    foreach (var row in snapshot.Rows.Where(item => item.PositionKey != null && pendingEdits.Contains(item.PositionKey)))
                    {
                        foreach (var previous in pendingEdits[row.PositionKey])
                        {
                            var changes = previous.Changes.ToDictionary(change => change.Value.Id, change => previous.Cells[change.Key]);
                            foreach (var field in row.EditableColumns)
                                if (changes.TryGetValue(field.Value.Id, out string value)) row.Cells[field.Key] = value;
                        }
                    }
                }
                var cellStyle = new Style(typeof(TextBlock), DataGridTextColumn.DefaultElementStyle);
                cellStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
                for (int i = 0; i < snapshot.Columns.Count; i++)
                {
                    string title = snapshot.Columns[i];
                    table.Columns.Add(new DataGridTextColumn
                    {
                        Header = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, ToolTip = title },
                        Binding = new Binding(nameof(SchedulePreviewRow.Cells) + "[" + i + "]")
                            { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                        Width = new DataGridLength(title == FreePosition.Name ? 310 : 105),
                        ElementStyle = cellStyle,
                        IsReadOnly = !snapshot.Rows.Any(row => row.EditableColumns.ContainsKey(i))
                    });
                }
                if (snapshot.QuantityStatuses.Count != 0)
                {
                    var calculationStyle = new Style(typeof(TextBlock), cellStyle);
                    var quantityError = new DataTrigger { Binding = new Binding(nameof(SchedulePreviewRow.HasQuantityError)), Value = true };
                    quantityError.Setters.Add(new Setter(ForegroundProperty, Brushes.DarkRed));
                    calculationStyle.Triggers.Add(quantityError);
                    table.Columns.Add(new DataGridTextColumn
                    {
                        Header = "Расчёт", Binding = new Binding(nameof(SchedulePreviewRow.QuantityCaption)),
                        IsReadOnly = true, Width = new DataGridLength(170), ElementStyle = calculationStyle
                    });
                }
                table.ItemsSource = snapshot.Rows;
                if (preferredGroup != null && snapshot.Rows.FirstOrDefault(row => row.IsGroup && row.Group?.Key == preferredGroup) is SchedulePreviewRow heading)
                {
                    table.SelectedItem = heading;
                    table.ScrollIntoView(heading);
                }
                note.Text = snapshot.AddError ?? CalculationSummary() ?? Hint;
                UpdateActions();
            }
            catch (Exception exception) { note.Text = exception.Message; }
        }

        private void DeletePosition(Func<bool> confirm)
        {
            CommitTable();
            var selected = SelectedPosition();
            if (selected == null || !confirm()) return;
            var pendingEdits = snapshot.Rows.Where(row => row.HasEdits && row.PositionKey != selected.PositionKey)
                .ToLookup(row => row.PositionKey, StringComparer.Ordinal);
            try
            {
                project.DeleteSchedulePosition(displayedSchedule.Id, selected.Group, selected.PositionKey);
                RefreshPreview(selected.Group.Key, pendingEdits);
                note.Text = "Позиция удалена из проекта." + (HasEdits() ? " Остальные правки не сохранены." : "");
            }
            catch (Exception exception)
            {
                note.Text = exception.Message;
                MessageBox.Show(this, exception.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void EditSettings()
        {
            CommitTable();
            if (HasEdits() || displayedSchedule == null || snapshot?.CanConfigure != true) return;
            string id = displayedSchedule.Id;
            try
            {
                var data = project.ReadScheduleSettings(id);
                var dialog = new ScheduleSettingsDialog(this, data, map => project.SaveScheduleSettings(map, data));
                if (dialog.ShowDialog() != true) return;
                RefreshPreview(null);
                if (snapshot != null)
                {
                    string summary = CalculationSummary();
                    note.Text = summary == null ? "Настройки сохранены на этом компьютере." : "Настройки сохранены на этом компьютере. " + summary;
                }
            }
            catch (Exception exception)
            {
                note.Text = exception.Message;
                MessageBox.Show(this, exception.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ApplyEdits()
        {
            CommitTable();
            var manualEdits = snapshot?.Rows.Where(row => row.HasEdits).ToList();
            if (displayedSchedule == null || manualEdits == null || (manualEdits.Count == 0 && !HasCalculationChanges()))
            {
                UpdateActions();
                return;
            }
            string group = (table.SelectedItem as SchedulePreviewRow)?.Group?.Key;
            try
            {
                int updated = project.EditSchedulePositions(displayedSchedule.Id, manualEdits,
                    snapshot.QuantityStatuses.Select(state => state.Position.Key).ToArray());
                RefreshPreview(group);
                var summary = CalculationSummary();
                if (updated > 0)
                    note.Text = $"Количество обновлено у позиций: {updated}." + (summary == null ? "" : " " + summary);
                else note.Text = summary ?? (manualEdits.Count != 0 ? "Правки сохранены в проекте." : "Количество уже актуально.");
            }
            catch (Exception exception)
            {
                note.Text = exception.Message;
                MessageBox.Show(this, exception.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void AddPosition(ScheduleGroup group, bool newSection = false)
        {
            CommitTable();
            if (HasEdits() || !(schedules.SelectedItem is Choice schedule) || snapshot == null ||
                (newSection ? snapshot.SectionFields.Count == 0 : snapshot.AddError != null || group == null)) return;
            var form = new StackPanel { Margin = new Thickness(12) };
            var calculation = new Button { Content = "ƒx", Width = 36, Margin = new Thickness(6, 0, 0, 0) };
            AutomationProperties.SetName(calculation, "Настроить расчёт количества");
            ToolTipService.SetShowOnDisabled(calculation, true);
            calculation.IsEnabled = snapshot.QuantityError == null && snapshot.QuantitySources.Count != 0;
            calculation.ToolTip = snapshot.QuantityError ?? (calculation.IsEnabled
                ? "Рассчитать количество по другой строке спецификации." : "Нет строк с однозначно определённым типоразмером.");
            var calculationPreview = new TextBlock
            {
                Margin = new Thickness(195, 0, 0, 5), Foreground = Brushes.DarkSlateGray,
                TextWrapping = TextWrapping.Wrap, MaxWidth = 301, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed
            };
            ScheduleQuantityRule quantityRule = null;
            var sectionInputs = new Dictionary<string, TextBox>(StringComparer.Ordinal);
            if (newSection)
            {
                if (snapshot.HeadingToEnable != null)
                    form.Children.Add(new TextBlock
                    {
                        Text = $"Заголовки будут включены по параметру «{snapshot.HeadingToEnable}». Он станет первым полем сортировки.",
                        TextWrapping = TextWrapping.Wrap, MaxWidth = 460, Margin = new Thickness(0, 0, 0, 8)
                    });
                var heading = snapshot.SectionFields.Last();
                int level = 0;
                foreach (var field in snapshot.SectionFields)
                {
                    level++;
                    sectionInputs.Add(field.Key, AddInput(form, field.Name,
                        field == heading ? "Заголовок раздела" : field.Caption ?? $"Уровень группировки {level}",
                        field == heading ? "" : group?.SectionValue(field.Key) ?? field.DefaultValue));
                }
            }
            form.Children.Add(new TextBlock
            {
                Text = newSection ? "Первая позиция" : group.Caption, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, newSection ? 8 : 0, 0, 8)
            });
            var inputs = new Dictionary<string, TextBox>(StringComparer.Ordinal);
            foreach (var field in ScheduleParameterMap.Fields)
            {
                if (!snapshot.ParameterMap.Includes(field.Key) || field.Key == ScheduleParameterMap.Position && !snapshot.HasPosition) continue;
                string parameter = snapshot.ParameterMap.Name(field.Key);
                var sectionField = newSection ? snapshot.SectionFields.FirstOrDefault(section => section.Name == parameter) : null;
                bool isQuantity = field.Key == FreePosition.Quantity;
                inputs.Add(field.Key, sectionField == null
                    ? AddInput(form, parameter, field.Caption, action: isQuantity ? calculation : null)
                    : sectionInputs[sectionField.Key]);
                if (isQuantity && sectionField == null) form.Children.Add(calculationPreview);
            }

            var dialog = new Window
            {
                Title = newSection ? "Новый раздел спецификации" : "Немоделируемая позиция",
                Owner = this, Content = form, ShowInTaskbar = false,
                SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var error = new TextBlock { Foreground = Brushes.DarkRed, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 };
            form.Children.Add(error);
            calculation.Click += (_, __) =>
            {
                var picker = new ScheduleQuantityDialog(dialog, snapshot.QuantitySources, quantityRule,
                    source => project.ScheduleQuantityParameters(schedule.Id, source),
                    (source, option) => project.ScheduleQuantityTotal(schedule.Id, source, option));
                if (picker.ShowDialog() != true) return;
                quantityRule = picker.Rule;
                var quantity = inputs[FreePosition.Quantity];
                quantity.IsReadOnly = quantityRule != null;
                calculationPreview.Visibility = quantityRule != null ? Visibility.Visible : Visibility.Collapsed;
                if (quantityRule != null)
                {
                    quantity.Text = Numbers.Write(picker.Quantity);
                    calculationPreview.Text = picker.Summary;
                    calculationPreview.ToolTip = quantityRule.SourceLabel;
                }
                error.Text = "";
            };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            var accept = new Button
            {
                Content = newSection ? "Добавить раздел" : "Добавить",
                IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0)
            };
            var cancel = new Button { Content = "Отмена", IsCancel = true, MinWidth = 90 };
            buttons.Children.Add(accept);
            buttons.Children.Add(cancel);
            form.Children.Add(buttons);
            string groupKey = group?.Key;
            accept.Click += (_, __) =>
            {
                var draft = new Record { Values = inputs.ToDictionary(pair => pair.Key, pair => pair.Value.Text) };
                try
                {
                    if (newSection)
                        groupKey = project.AddScheduleSection(schedule.Id, group, draft,
                            sectionInputs.ToDictionary(pair => pair.Key, pair => pair.Value.Text), snapshot.HeadingToEnable, quantityRule);
                    else
                        project.AddSchedulePosition(schedule.Id, group, draft, quantityRule);
                    dialog.DialogResult = true;
                }
                catch (Exception exception) { error.Text = exception.Message; }
            };
            if (dialog.ShowDialog() != true) return;
            RefreshPreview(groupKey);
            string warning = project.HideFromExport(false);
            note.Text = warning ?? (newSection ? "Раздел с первой позицией добавлен." : "Позиция добавлена. Спецификация обновлена.");
        }

        private static TextBox AddInput(StackPanel form, string parameter, string caption, string value = "", Button action = null)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            row.Children.Add(new TextBlock { Text = caption, ToolTip = parameter, Width = 195, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            var input = new TextBox { MinWidth = 265, Text = value };
            if (action != null)
            {
                DockPanel.SetDock(action, Dock.Right);
                row.Children.Add(action);
            }
            row.Children.Add(input);
            form.Children.Add(row);
            return input;
        }
    }

    internal sealed class ScheduleSectionField
    {
        public ScheduleSectionField(string key, string name, string defaultValue, string caption = null)
        {
            Key = key;
            Name = name;
            DefaultValue = defaultValue;
            Caption = caption;
        }

        public string Key { get; }
        public string Name { get; }
        public string DefaultValue { get; }
        public string Caption { get; }
    }
}
