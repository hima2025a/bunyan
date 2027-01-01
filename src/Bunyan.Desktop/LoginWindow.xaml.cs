using System.Windows;
using Bunyan.Application;

namespace Bunyan.Desktop;

public partial class LoginWindow : Window
{
    private readonly IAuthenticationService _authentication;

    /// <summary>صحيح لو نجح تسجيل الدخول؛ الشاشة تُغلق نفسها ويقرأ التطبيق النتيجة.</summary>
    public bool SignInSucceeded { get; private set; }

    public LoginWindow(IAuthenticationService authentication)
    {
        InitializeComponent();
        _authentication = authentication;
        Loaded += (_, _) => UserNameBox.Focus();
    }

    private async void OnSignInClick(object sender, RoutedEventArgs e)
    {
        SignInButton.IsEnabled = false;
        MessageText.Text = "";

        try
        {
            var result = await _authentication.SignInAsync(
                new SignInRequest(UserNameBox.Text, PasswordBox.Password));

            if (result.Success)
            {
                SignInSucceeded = true;
                UiLog.Write("نجح تسجيل الدخول");
                Close();
                return;
            }

            MessageText.Text = result.Failure switch
            {
                AuthFailure.LockedOut => "الحساب مقفل مؤقتًا بعد محاولات فاشلة. حاول بعد 15 دقيقة.",
                AuthFailure.Inactive => "الحساب معطّل. راجع مدير النظام.",
                _ => "اسم المستخدم أو كلمة المرور غير صحيحة.",
            };
        }
        catch (Exception exception)
        {
            MessageText.Text = "تعذّر تسجيل الدخول: " + exception.Message;
        }
        finally
        {
            SignInButton.IsEnabled = true;
        }
    }
}
