using FlaUI.Core.AutomationElements;

namespace Bunyan.UiTests;

/// <summary>
/// المسار الكامل من الواجهة: تجهيز أول ← دخول ← المستخدمون ← الأدوار ← سجل التدقيق ←
/// إنشاء مستخدم بصلاحية محدودة ← خروج ← دخول به ← لا وصول للشاشات المحمية.
/// </summary>
public sealed class FirstRunUiTests
{
    private const string AdminUser = "admin";
    private const string AdminPassword = "Ui-Admin-2027!";
    private const string ViewerUser = "viewer1";
    private const string ViewerPassword = "Ui-Viewer-2027!";

    [Fact]
    public void First_run_setup_login_screens_and_sign_out()
    {
        var database = Path.Combine(Path.GetTempPath(), $"bunyan-ui-{Guid.NewGuid():N}.db");
        using var ui = new UiDriver(database);

        try
        {

            // 1) التجهيز الأول
            var wizard = ui.WaitForWindow("التجهيز الأول");
            UiDriver.Type(wizard, "Setup.CompanyName", "شركة الواجهة");
            UiDriver.Type(wizard, "Setup.Country", "EG");
            UiDriver.Type(wizard, "Setup.Currency", "EGP");
            UiDriver.Type(wizard, "Setup.UserName", AdminUser);
            UiDriver.Type(wizard, "Setup.DisplayName", "مدير الواجهة");
            UiDriver.Type(wizard, "Setup.Password", AdminPassword);
            UiDriver.Type(wizard, "Setup.Confirm", AdminPassword);
            UiDriver.Click(wizard, "Setup.Create");

            // 2) شاشة الدخول تظهر بعد التجهيز
            var login = ui.WaitForWindow("تسجيل الدخول");
            UiDriver.Type(login, "Login.UserName", AdminUser);
            UiDriver.Type(login, "Login.Password", AdminPassword);
            UiDriver.Click(login, "Login.SignIn");

            // 3) الشاشة الرئيسية وأزرار الإدارة
            var main = ui.WaitForWindow("بُنيان");
            Assert.True(UiDriver.ElementExists(main, "Main.Users"), "زر المستخدمين غير موجود للمدير.");
            Assert.True(UiDriver.ElementExists(main, "Main.Roles"), "زر الأدوار غير موجود للمدير.");
            Assert.True(UiDriver.ElementExists(main, "Main.Audit"), "زر سجل التدقيق غير موجود للمدير.");

            // 4) شاشة المستخدمين: إنشاء مستخدم بدور مطّلع
            UiDriver.Click(main, "Main.Users");
            var users = ui.WaitForWindowOrElement("المستخدمون", "Users.Grid");
            UiDriver.Type(users, "Users.NewUserName", ViewerUser);
            UiDriver.Type(users, "Users.NewDisplayName", "مستخدم مطّلع");
            UiDriver.Type(users, "Users.NewPassword", ViewerPassword);

            var roleCombo = UiDriver.WaitForElement(users, "Users.Role").AsComboBox();
            var viewerItem = roleCombo.Items.FirstOrDefault(i => i.Text.Contains("مطّلع"))
                             ?? throw new InvalidOperationException("دور «مطّلع» غير موجود في القائمة.");
            viewerItem.Select();
            UiDriver.Click(users, "Users.Create");
            Thread.Sleep(1000);
            ui.Close(users);
            Assert.True(UiDriver.ElementExists(main, "Main.Roles"), "الشاشة الرئيسية أُغلقت بعد إغلاق شاشة المستخدمين.");

            // 5) شاشتا الأدوار وسجل التدقيق تُفتحان للمدير
            UiDriver.Click(main, "Main.Roles");
            var roles = ui.WaitForWindowOrElement("الأدوار والصلاحيات", "Roles.Grid");
            Assert.True(UiDriver.ElementExists(roles, "Roles.Grid"), "جدول الأدوار فارغ أو غير موجود.");
            ui.Close(roles);

            UiDriver.Click(main, "Main.Audit");
            var audit = ui.WaitForWindowOrElement("سجل التدقيق", "Audit.Grid");
            Assert.True(UiDriver.ElementExists(audit, "Audit.Grid"), "جدول سجل التدقيق غير موجود.");
            ui.Close(audit);

            // 6) تسجيل الخروج يعيد شاشة الدخول
            UiDriver.Click(main, "Main.SignOut");
            var loginAgain = ui.WaitForWindow("تسجيل الدخول");

            // 7) الدخول بحساب بصلاحية محدودة: لا شاشات إدارة
            UiDriver.Type(loginAgain, "Login.UserName", ViewerUser);
            UiDriver.Type(loginAgain, "Login.Password", ViewerPassword);
            UiDriver.Click(loginAgain, "Login.SignIn");

            var viewerMain = ui.WaitForWindow("بُنيان");
            Assert.False(UiDriver.ElementExists(viewerMain, "Main.Users"), "المستخدم المحدود يرى زر المستخدمين.");
            Assert.False(UiDriver.ElementExists(viewerMain, "Main.Roles"), "المستخدم المحدود يرى زر الأدوار.");
            Assert.False(UiDriver.ElementExists(viewerMain, "Main.Audit"), "المستخدم المحدود يرى زر سجل التدقيق.");

            // 8) خروجه يعيد شاشة الدخول مرة أخرى
            UiDriver.Click(viewerMain, "Main.SignOut");
            ui.WaitForWindow("تسجيل الدخول");
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"فشل اختبار الواجهة: {exception.Message}{Environment.NewLine}{ui.CollectDiagnostics()}",
                exception);
        }
        finally
        {
            TryDelete(database);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
            // ملف قاعدة ما زال مفتوحًا؛ لا نُفشل الاختبار بسببه.
        }
    }
}
