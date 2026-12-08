using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Autodesk.Revit.DB;

namespace CopyRoomTags
{
    internal sealed class PlanChoice : INotifyPropertyChanged
    {
        private bool selected;

        internal PlanChoice(ViewPlan view, bool matchesLevel)
        {
            View = view;
            MatchesLevel = matchesLevel;
        }

        internal ViewPlan View { get; }
        internal bool MatchesLevel { get; }
        public string Name => View.Name;
        public string LevelName => View.GenLevel.Name;

        public bool Selected
        {
            get => selected;
            set
            {
                if (selected == value)
                    return;
                selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    public partial class SourceWindow : Window
    {
        // Architectural and discipline models can differ slightly in level elevation.
        private const double LevelTolerance = 10 / 304.8;
        private readonly ViewPlan target;
        private List<PlanChoice> allPlans = new List<PlanChoice>();
        private List<PlanChoice> shownPlans = new List<PlanChoice>();

        internal SourceWindow(ViewPlan target, IReadOnlyList<RevitLinkInstance> links)
        {
            this.target = target;
            InitializeComponent();
            HostViewName.Text = "Куда: " + target.Name;
            Links.ItemsSource = links.Select(link => new LinkChoice(link)).ToList();
            Links.SelectedIndex = 0;
        }

        internal RevitLinkInstance Link => ((LinkChoice)Links.SelectedItem).Link;
        internal IReadOnlyList<ViewPlan> SelectedPlans { get; private set; }
        internal bool ReplaceExisting => Replace.IsChecked == true;

        internal static bool MatchesTargetLevel(ViewPlan source, ViewPlan target, Transform linkTransform)
        {
            var levelOrigin = new XYZ(0, 0, source.GenLevel.ProjectElevation);
            return Math.Abs(linkTransform.OfPoint(levelOrigin).Z - target.GenLevel.ProjectElevation) <= LevelTolerance;
        }

        private void LinkChanged(object sender, SelectionChangedEventArgs args)
        {
            if (!(Links.SelectedItem is LinkChoice choice))
                return;

            var source = choice.Link.GetLinkDocument();
            var transform = choice.Link.GetTotalTransform();
            allPlans = new FilteredElementCollector(source).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .Where(CopyCommand.IsRoomPlan)
                .Where(view => FilteredElementCollector.IsViewValidForElementIteration(source, view.Id))
                .OrderBy(view => view.GenLevel.ProjectElevation)
                .ThenBy(view => view.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(view => new PlanChoice(view, MatchesTargetLevel(view, target, transform)))
                .ToList();

            foreach (var plan in allPlans)
                plan.PropertyChanged += (_, __) => UpdateCount();

            RefreshPlans();
        }

        private void FilterChanged(object sender, RoutedEventArgs args)
        {
            if (Plans != null)
                RefreshPlans();
        }

        private void RefreshPlans()
        {
            shownPlans = allPlans.Where(plan => SameLevel.IsChecked != true || plan.MatchesLevel).ToList();
            Plans.ItemsSource = shownPlans;
            EmptyPlans.Visibility = shownPlans.Count == 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            EmptyPlans.Text = allPlans.Count == 0
                ? "В выбранной связи нет подходящих планов."
                : "На этом уровне планов нет. Снимите флажок, чтобы увидеть планы других уровней.";
            UpdateCount();
        }

        private void UpdateCount()
        {
            if (SelectionCount == null)
                return;
            int count = shownPlans.Count(plan => plan.Selected);
            SelectionCount.Text = $"Выбрано: {count}";
        }

        private void PlanKeyDown(object sender, KeyEventArgs args)
        {
            if (args.Key == Key.Space && args.OriginalSource == sender
                && ((ListBoxItem)sender).DataContext is PlanChoice plan)
            {
                plan.Selected = !plan.Selected;
                args.Handled = true;
            }
        }

        private void RunClicked(object sender, RoutedEventArgs args)
        {
            SelectedPlans = shownPlans.Where(plan => plan.Selected).Select(plan => plan.View).ToList();
            if (SelectedPlans.Count == 0)
            {
                var instruction = shownPlans.Count == 0 ? EmptyPlans.Text
                    : "Отметьте флажком хотя бы один план в списке.";
                MessageBox.Show(this, instruction, App.Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            DialogResult = true;
        }

        private sealed class LinkChoice
        {
            internal LinkChoice(RevitLinkInstance link) => Link = link;
            internal RevitLinkInstance Link { get; }
            public string Label => $"{Link.Name}  [ID {Link.Id}]";
        }
    }
}
