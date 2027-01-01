using System.Windows;
using Bunyan.Application;
using Bunyan.Domain;

namespace Bunyan.Desktop;

/// <summary>شاشة الأدوار والصلاحيات. كل تغيير يمر عبر IRoleManagementService الذي يفرض ManageUsers ويسجّل الحدث.</summary>
public partial class RolesWindow : Window
{
    private readonly IRoleManagementService _roles;

    public RolesWindow(IRoleManagementService roles)
    {
        InitializeComponent();
        _roles = roles;
        Loaded += async (_, _) => await ReloadAsync();
        Closed += (_, _) => UiLog.Write("أُغلقت نافذة RolesWindow");
    }

    private async Task ReloadAsync()
    {
        try
        {
            RolesGrid.ItemsSource = await _roles.ListAsync();
            MessageText.Text = "";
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

    private Permission SelectedPermissions()
    {
        var permissions = Permission.None;
        if (ViewAccountingCheck.IsChecked == true) permissions |= Permission.ViewAccounting;
        if (PostDocumentsCheck.IsChecked == true) permissions |= Permission.PostDocuments;
        if (CancelDocumentsCheck.IsChecked == true) permissions |= Permission.CancelDocuments;
        if (ManageMasterDataCheck.IsChecked == true) permissions |= Permission.ManageMasterData;
        if (ManageUsersCheck.IsChecked == true) permissions |= Permission.ManageUsers;
        if (ViewAuditLogCheck.IsChecked == true) permissions |= Permission.ViewAuditLog;
        return permissions;
    }

    private void LoadPermissions(Permission permissions)
    {
        ViewAccountingCheck.IsChecked = permissions.HasFlag(Permission.ViewAccounting);
        PostDocumentsCheck.IsChecked = permissions.HasFlag(Permission.PostDocuments);
        CancelDocumentsCheck.IsChecked = permissions.HasFlag(Permission.CancelDocuments);
        ManageMasterDataCheck.IsChecked = permissions.HasFlag(Permission.ManageMasterData);
        ManageUsersCheck.IsChecked = permissions.HasFlag(Permission.ManageUsers);
        ViewAuditLogCheck.IsChecked = permissions.HasFlag(Permission.ViewAuditLog);
    }

    private async void OnCreateClick(object sender, RoutedEventArgs e) =>
        await RunAsync(async () =>
        {
            await _roles.CreateAsync(new CreateRoleRequest(RoleNameBox.Text, SelectedPermissions()));
            RoleNameBox.Clear();
        });

    private async void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (RolesGrid.SelectedItem is not RoleSummary role)
        {
            MessageText.Text = "اختر دورًا من الجدول أولًا.";
            return;
        }

        await RunAsync(() => _roles.UpdatePermissionsAsync(role.Id, SelectedPermissions()));
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (RolesGrid.SelectedItem is not RoleSummary role)
        {
            MessageText.Text = "اختر دورًا من الجدول أولًا.";
            return;
        }

        await RunAsync(() => _roles.DeleteAsync(role.Id));
    }

    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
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
