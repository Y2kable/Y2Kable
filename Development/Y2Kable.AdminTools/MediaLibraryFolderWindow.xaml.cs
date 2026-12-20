using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public partial class MediaLibraryFolderWindow : Window
{
    readonly ParentMediaFolderStore store;
    public MediaLibraryFolderWindow(string? configPath = null, bool setup = false)
    {
        InitializeComponent();
        store = new(configPath);
        FolderText.Text = store.Read();
        SkipButton.Visibility = setup ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.Content = setup ? "Save and Continue" : "Save";
        FolderStatus.Text = string.IsNullOrEmpty(FolderText.Text) ? "No parent folder selected. You can add programs normally." : "Current saved folder. Availability is checked when you save.";
    }

    string? Pick(string title)
    {
        var picker = new OpenFolderDialog { Title = title, Multiselect = false, InitialDirectory = store.BrowseStart() };
        return picker.ShowDialog(this) == true ? picker.FolderName : null;
    }
    void Select_Click(object sender, RoutedEventArgs e) { var folder = Pick("Select Existing Folder"); if (folder is not null) FolderText.Text = folder; }
    void Clear_Click(object sender, RoutedEventArgs e) { FolderText.Clear(); FolderStatus.Text = "Click Save to clear this preference. Imported programs keep their existing locations."; }
    void Skip_Click(object sender, RoutedEventArgs e)
    {
        // Canceling a new choice leaves existing server configuration intact.
        DialogResult = true;
    }
    void Create_Click(object sender, RoutedEventArgs e)
    {
        var parent = Pick("Choose where to create your media folder");
        if (parent is null) return;
        var name = new TextBox { Text = "Y2Kable Media", Margin = new Thickness(0,12,0,16), MinWidth = 360, Padding = new Thickness(8) };
        var body = new StackPanel { Margin = new Thickness(20) };
        var dialog = new Window { Title = "Create New Folder", Owner = this, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = body };
        body.Children.Add(new TextBlock { Text = "New folder name" }); body.Children.Add(name);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var create = new Button { Content = "Create Folder", Padding = new Thickness(14,8,14,8), IsDefault = true };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(14,8,14,8), Margin = new Thickness(12,0,0,0), IsCancel = true };
        buttons.Children.Add(create);buttons.Children.Add(cancel);body.Children.Add(buttons);
        create.Click += (_, _) =>
        {
            var leaf = name.Text.Trim();
            if (leaf.Length == 0 || leaf is "." or ".." || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            { MessageBox.Show(dialog,"Enter a folder name without slashes or special path characters.","Folder name",MessageBoxButton.OK,MessageBoxImage.Warning); return; }
            try
            {
                FolderText.Text = ParentMediaFolderStore.Create(parent,leaf);dialog.DialogResult = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                dialog.DialogResult = false;
                if (ChooseAfterWarning("Windows could not create that folder. Check its location and access permissions.")) FolderText.Clear();
                else Select_Click(sender,e);
            }
        };
        dialog.ShowDialog();
    }

    async void Save_Click(object sender, RoutedEventArgs e)
    {
        IsEnabled = false;
        var selected = FolderText.Text;
        var check = await Task.Run(() => ParentMediaFolderStore.Check(selected));
        IsEnabled = true;
        if (check.Error is not null)
        {
            var without = ChooseAfterWarning(check.Error);
            if (!without) { Select_Click(sender,e); return; }
            selected = "";FolderText.Clear();
        }
        try { store.Save(selected); DialogResult = true; }
        catch (Exception ex) { MessageBox.Show(this,"The folder preference was not saved. Your existing configuration is unchanged.\n\n"+ex.Message,"Could not save preference",MessageBoxButton.OK,MessageBoxImage.Warning); }
    }

    bool ChooseAfterWarning(string reason)
    {
        var panel = new StackPanel { Margin = new Thickness(20) };
        var warning = new Window { Title = "Media folder unavailable", Owner = this, Width = 620, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel };
        panel.Children.Add(new TextBlock { Text = "⚠  " + reason + "\n\nY2Kable can continue without a parent folder. Your imported programs remain unchanged.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,20) });
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var another = new Button { Content = "Choose Another Folder", Padding = new Thickness(12,8,12,8), IsDefault = true };
        var skip = new Button { Content = "Continue Without Parent Folder", Padding = new Thickness(12,8,12,8), Margin = new Thickness(10,0,0,0) };
        another.Click += (_,_) => warning.DialogResult = false;
        skip.Click += (_,_) => warning.DialogResult = true;
        buttons.Children.Add(another);buttons.Children.Add(skip);panel.Children.Add(buttons);
        return warning.ShowDialog() == true;
    }
}
