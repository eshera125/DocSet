using System.Windows.Controls;
using System.Windows;

namespace DocSet.Desktop.Views;

public partial class PeopleView : UserControl
{
    private bool _compact;
    private GridLength _peopleHeight;
    private GridLength _assignmentsHeight;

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
        AssignmentsPane.Visibility = !compact || assignments ? Visibility.Visible : Visibility.Collapsed;
        if (_compact == compact) return;
        _compact = compact;
        if (compact)
        {
            _peopleHeight = PeopleRow.Height;
            _assignmentsHeight = AssignmentsRow.Height;
            PeopleRow.MinHeight = AssignmentsRow.MinHeight = 0;
            PeopleRow.Height = new GridLength(1, GridUnitType.Star);
            AssignmentsRow.Height = new GridLength(0);
            Grid.SetRow(AssignmentsPane, 1);
        }
        else
        {
            Grid.SetRow(AssignmentsPane, 3);
            PeopleRow.Height = _peopleHeight;
            AssignmentsRow.Height = _assignmentsHeight;
            PeopleRow.MinHeight = 160;
            AssignmentsRow.MinHeight = 190;
        }
    }
}
