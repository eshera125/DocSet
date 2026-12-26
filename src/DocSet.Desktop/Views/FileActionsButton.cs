using System.Windows;
using System.Windows.Controls;

namespace DocSet.Desktop.Views;

public sealed class FileActionsButton : Button
{
    protected override void OnClick()
    {
        base.OnClick();
        MainWindow.OpenButtonMenu(this);
    }
}
