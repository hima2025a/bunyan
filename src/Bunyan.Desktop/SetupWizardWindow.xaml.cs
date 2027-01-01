using System.Windows;
using Bunyan.Application;

namespace Bunyan.Desktop;

/// <summary>معالج التجهيز الأول: شركة واحدة + مدير نظام، بكلمة مرور يختارها المستخدم.</summary>
public partial class SetupWizardWindow : Window
{
    private readonly ISetupService _setup;

    public SetupWizardWindow(ISetupService setup)
    {
        InitializeComponent();
        _setup = setup;
        Loaded += (_, _) => CompanyNameBox.Focus();
    }

    private async void OnCreateClick(object sender, RoutedEventArgs e)
    {
        CreateButton.IsEnabled = false;
        MessageText.Text = "";

        try
        {
            await _setup.CompleteAsync(new SetupRequest(
                CompanyNameBox.Text,
                CountryBox.Text,
                CurrencyBox.Text,
                UserNameBox.Text,
                DisplayNameBox.Text,
                PasswordBox.Password,
                ConfirmBox.Password));

            DialogResult = true;
        }
        catch (BunyanException failure)
        {
            MessageText.Text = failure.Message;
        }
        catch (Exception exception)
        {
            MessageText.Text = "تعذّر إتمام التجهيز: " + exception.Message;
        }
        finally
        {
            CreateButton.IsEnabled = true;
        }
    }
}
