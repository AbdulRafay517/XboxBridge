using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XboxBridge.App.Shared;

namespace XboxBridge.App.Features.FirstRun;

public sealed partial class FirstRunDialog : ContentDialog
{
    private readonly FolderList _folders = App.Services.GetRequiredService<FolderList>();
    private bool _isAtKey;
    private bool _isPicking;

    public FirstRunDialog(XamlRoot root)
    {
        XamlRoot = root;
        InitializeComponent();
    }

    private void Dialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        _folders.PropertyChanged += Folders_PropertyChanged;
        _folders.TellInstead = ShowMessage;
    }

    private void Dialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        _folders.PropertyChanged -= Folders_PropertyChanged;
        _folders.TellInstead = null;
    }

    private void ShowMessage(Notice? notice) => MessageBar.Show(notice);

    private void Folders_PropertyChanged(object? sender, PropertyChangedEventArgs e) => ShowWhatIsPossible();

    private void KeyBox_Typed(object? sender, EventArgs e) => ShowWhatIsPossible();

    private void ShowWhatIsPossible() => IsPrimaryButtonEnabled = _isAtKey ? KeyBox.HasText : _folders.HasAny;

    private async void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_isPicking)
        {
            return;
        }

        _isPicking = true;
        ShowMessage(null);
        try
        {
            if (await Pickers.PickFolderAsync(XamlRoot, _folders.Tell) is { } folder)
            {
                await _folders.AddAsync(folder);
            }
        }
        finally
        {
            _isPicking = false;
        }
    }

    private async void Primary_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (!_isAtKey)
        {
            ShowKeyStep();
            return;
        }

        // Stays open unless the key is saved; the box says why.
        ContentDialogButtonClickDeferral deferral = args.GetDeferral();
        try
        {
            args.Cancel = !await KeyBox.SaveAsync();
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void Skip_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (!_isAtKey)
        {
            args.Cancel = true;
            ShowKeyStep();
        }
    }

    private void ShowKeyStep()
    {
        _isAtKey = true;
        ShowMessage(null);
        Title = "Get better covers";
        PrimaryButtonText = "Finish";
        FolderStep.Visibility = Visibility.Collapsed;
        KeyStep.Visibility = Visibility.Visible;
        ShowWhatIsPossible();
        KeyBox.UpdateLayout();
        KeyBox.FocusBox();
    }
}
