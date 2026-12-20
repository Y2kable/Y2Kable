using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Y2Kable.AdminTools;

public sealed class HouseholdPinWindow : MetadataEditorWindow
{
    public PasswordBox CurrentPin { get; } = PinInput("Current PIN");
    public PasswordBox NewPin { get; } = PinInput("New PIN");
    public PasswordBox ConfirmPin { get; } = PinInput("Confirm new PIN");
    private bool _saving;
    public HouseholdPinWindow(FamilyControlsModel model) : base(model.HasPin ? "Change household PIN" : "Set household PIN", "Use 4–8 digits. The PIN is never shown or saved as plain text.", 530, 455)
    {
        var fields = new StackPanel(); Body.Children.Add(fields);
        void AddField(string label, PasswordBox input) { fields.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 5) }); fields.Children.Add(input); }
        if (model.HasPin) AddField("Current PIN", CurrentPin);
        AddField("New PIN", NewPin); AddField("Confirm new PIN", ConfirmPin);
        var error = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(244, 240, 154)), TextWrapping = TextWrapping.Wrap };
        fields.Children.Add(error);
        var save = Button("Save PIN", () => { }); save.IsDefault = true; Footer.Children.Add(save);
        save.Background = new SolidColorBrush(Color.FromRgb(23, 59, 104)); save.Foreground = Brushes.White;
        foreach (var button in Footer.Children.OfType<Button>())
        {
            button.Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse("<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'><Border Background='{TemplateBinding Background}' BorderBrush='#14181B' BorderThickness='1' CornerRadius='12'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' Margin='{TemplateBinding Padding}'/></Border></ControlTemplate>");
        }
        save.Click += async (_, _) =>
        {
            _saving = true; save.IsEnabled = false; error.Text = "Saving…";
            try
            {
                await model.SetPinAsync(CurrentPin.Password, NewPin.Password, ConfirmPin.Password);
                _saving = false; DialogResult = true;
            }
            catch (Exception ex) { error.Text = ex.Message; }
            finally { _saving = false; save.IsEnabled = true; }
        };
        Closing += (_, e) => { if (_saving) { e.Cancel = true; return; } CurrentPin.Clear(); NewPin.Clear(); ConfirmPin.Clear(); };
        Loaded += (_, _) => (model.HasPin ? CurrentPin : NewPin).Focus();
    }
    private static PasswordBox PinInput(string label)
    {
        var input = new PasswordBox { MaxLength = 8, FontSize = 20, Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 12),
            Background = new SolidColorBrush(Color.FromRgb(32, 37, 42)), Foreground = Brushes.White, BorderBrush = Brushes.Gray };
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        return input;
    }
}
