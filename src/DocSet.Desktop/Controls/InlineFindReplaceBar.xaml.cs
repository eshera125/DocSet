using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DocSet.Desktop.ViewModels;

namespace DocSet.Desktop.Controls;

/// <summary>Единая немодальная панель поиска и замены поверх таблицы для актов и материалов.</summary>
public partial class InlineFindReplaceBar : UserControl
{
    public InlineFindReplaceBar()
    {
        InitializeComponent();
        DocSet.Desktop.Views.ActionLabels.Track(this);
    }

    public event EventHandler? ClosedByEscape;

    public void FocusQuery()
    {
        GridFindText.Focus();
        GridFindText.SelectAll();
    }

    private void OnFindTextKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not IInlineFindHost vm) return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            vm.NavigateFind(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            vm.IsFindBarOpen = false;
            ClosedByEscape?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnReplaceTextKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not IInlineFindHost vm) return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            vm.ExecuteReplace(all: false);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            vm.IsFindBarOpen = false;
            ClosedByEscape?.Invoke(this, EventArgs.Empty);
        }
    }
}
