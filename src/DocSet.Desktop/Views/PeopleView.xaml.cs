using System.Windows.Controls;
using System.Windows;

namespace DocSet.Desktop.Views;

public partial class PeopleView : UserControl
{
    public PeopleView()
    {
        InitializeComponent();
        DocSet.Desktop.Views.ActionLabels.Track(this);
        SizeChanged += (_, _) => UpdateMode();
    }

    private void OnLayoutChanged(object sender, RoutedEventArgs e) => UpdateMode();

    private void UpdateMode()
    {
        if (AssignmentRows is null) return;
        bool compact = ActualHeight < 530 || ActualWidth < 580;
        bool assignments = compact && ShowAssignments.IsChecked == true;
        ShowAssignments.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        ShowAssignments.Content = assignments ? "К списку людей" : "Назначения";
        PersonRows.Visibility = assignments ? Visibility.Collapsed : Visibility.Visible;
        PeopleSplitter.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        AssignmentsLabel.Visibility = AssignmentRows.Visibility = !compact || assignments ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRowSpan(PersonRows, compact ? 4 : 1);
        Grid.SetRow(AssignmentsLabel, compact ? 1 : 3);
        Grid.SetRow(AssignmentRows, compact ? 2 : 4);
        Grid.SetRowSpan(AssignmentRows, compact ? 3 : 1);
        if (Content is Grid panel)
            panel.RowDefinitions[1].Height = assignments ? GridLength.Auto : new GridLength(2, GridUnitType.Star);
    }
}
