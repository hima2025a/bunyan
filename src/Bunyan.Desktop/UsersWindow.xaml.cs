using System.Windows;
using Bunyan.Application;

namespace Bunyan.Desktop;

/// <summary>إدارة المستخدمين: كل الأوامر تمر عبر IUserManagementService الذي يفرض صلاحية ManageUsers.</summary>
public partial class UsersWindow : Window
{
    private readonly IUserManagementService _users;

    public UsersWindow(IUserManagementService users)
    {
        InitializeComponent();
        _users = users;
        Loaded += async (_, _) => await ReloadAsync();
        Closed += (_, _) => UiLog.Write("أُغلقت نافذة UsersWindow");
    }

    private async Task ReloadAsync()
    {
        try
        {
            RoleCombo.ItemsSource = await _users.ListRolesAsync();
            UsersGrid.ItemsSource = await _users.ListAsync();
        }
        catch (BunyanException failure)
        {
            MessageText.Text = failure.Message;
        }
        catch (Exception exception)
        {
            UiLog.Write("فشل تحميل بيانات الشاشة", exception);
            MessageText.Text = "تعذّر تحميل البيانات: " + exception.Message;
        }
    }

    private UserSummary? Selected => UsersGrid.SelectedItem as UserSummary;

    private async void OnCreateClick(object sender, RoutedEventArgs e)
    {
        if (RoleCombo.SelectedItem is not RoleSummary role)
        {
            MessageText.Text = "اختر الدور أولًا.";
            return;
        }

        await RunAsync(async () =>
        {
            await _users.CreateAsync(new CreateUserRequest(
                NewUserNameBox.Text, NewDisplayNameBox.Text, NewPasswordBox.Password, role.Id));
            MessageText.Text = "";
            NewUserNameBox.Clear();
            NewDisplayNameBox.Clear();
            NewPasswordBox.Clear();
        });
    }

    private async void OnResetClick(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } user || string.IsNullOrEmpty(NewPasswordBox.Password))
        {
            MessageText.Text = "اختر مستخدمًا واكتب كلمة المرور الجديدة في حقل كلمة المرور.";
            return;
        }

        await RunAsync(async () =>
        {
            await _users.ResetPasswordAsync(new ResetPasswordRequest(user.Id, NewPasswordBox.Password));
            NewPasswordBox.Clear();
        });
    }

    private async void OnToggleActiveClick(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } user)
        {
            MessageText.Text = "اختر مستخدمًا من الجدول.";
            return;
        }

        await RunAsync(() => _users.SetActiveAsync(user.Id, !user.IsActive));
    }

    private async void OnChangeRoleClick(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } user || RoleCombo.SelectedItem is not RoleSummary role)
        {
            MessageText.Text = "اختر مستخدمًا من الجدول والدور المطلوب من القائمة.";
            return;
        }

        await RunAsync(() => _users.ChangeRoleAsync(user.Id, role.Id));
    }

    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
            MessageText.Text = "";
            await ReloadAsync();
        }
        catch (BunyanException failure)
        {
            MessageText.Text = failure.Message;
        }
        catch (Exception exception)
        {
            MessageText.Text = "تعذّر تنفيذ العملية: " + exception.Message;
        }
    }
}
