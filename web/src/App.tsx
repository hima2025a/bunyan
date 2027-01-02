import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import {
  api, ApiError, P, money, toMinor, statusName, certificateStatusName, certificateKindName, CHEQUE_KINDS, CHEQUE_STATUS, EXPENSE_CATEGORIES, MOVEMENT_NAMES, PAYROLL_STATUS, PURCHASE_STATUS, STORE_KINDS, STORE_STATUS,
  type AuditEntry, type Certificate, type CertificateLineInput, type FinanceMovement, type Me,
  type MovementBalance, type Permission, type Project, type ProjectProfit, type PurchaseInvoice,
  type AccountBalanceRow, type AgeingRow, type FiscalPeriod, type OpeningBalance, type Cheque, type ChequeTotal, type Employee, type Equipment, type EquipmentTotal, type EquipmentUsage, type Expense, type ExpenseTotal,
  type PayrollRun,
  type LedgerRow, type PayeeBalance, type Payment, type ProjectMovementRow, type RoleSummary,
  type StoreDocument, type StoreItem, type TrialBalanceRow,
  type Supplier, type UserSummary, type BackupFile, type Party, PARTY_KINDS, type Account, type PartyStatement, type PartyOpeningPreview, type VatReport, type OpenDocument, type PaymentAllocationView, type AttachmentView, type ImportResult, type ApprovalPolicy,
} from './api';

type Screen = 'projects' | 'certificates' | 'movements' | 'purchases' | 'stores' | 'payments' | 'expenses' | 'equipment' | 'payroll' | 'cheques' | 'report' | 'financial' | 'closing' | 'users' | 'roles' | 'audit' | 'backup' | 'parties' | 'accounts';

export default function App() {
  const [booting, setBooting] = useState(true);
  const [setupComplete, setSetupComplete] = useState(true);
  const [me, setMe] = useState<Me | null>(null);
  const [error, setError] = useState('');

  const refreshMe = useCallback(async () => {
    try {
      setMe(await api.me());
      return true;
    } catch {
      setMe(null);
      return false;
    }
  }, []);

  useEffect(() => {
    (async () => {
      try {
        const state = await api.setupState();
        setSetupComplete(state.isComplete);
        if (state.isComplete) await refreshMe();
      } catch (failure) {
        setError(describe(failure));
      } finally {
        setBooting(false);
      }
    })();
  }, [refreshMe]);

  if (booting) return <div className="center">جارٍ التحميل…</div>;

  if (!setupComplete) {
    return <SetupScreen onDone={async () => { setSetupComplete(true); await refreshMe(); }} />;
  }

  if (!me) {
    return <LoginScreen onSignedIn={async () => { await refreshMe(); }} />;
  }

  // كلمة مرور مؤقتة: لا يُفتح النظام قبل تغييرها.
  if (me.mustChangePassword) {
    return <ChangePasswordScreen displayName={me.displayName} onChanged={async () => { await refreshMe(); }} />;
  }

  return (
    <Shell
      me={me}
      onSignedOut={() => setMe(null)}
      banner={error}
    />
  );
}

function describe(failure: unknown): string {
  if (failure instanceof ApiError) return failure.message;
  return failure instanceof Error ? failure.message : 'خطأ غير متوقع.';
}

function SetupScreen({ onDone }: { onDone: () => Promise<void> }) {
  const [form, setForm] = useState({
    companyName: '', countryCode: 'EG', currencyCode: 'EGP',
    administratorUserName: 'admin', administratorDisplayName: '', password: '', confirmPassword: '',
  });
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  const set = (key: keyof typeof form) => (event: React.ChangeEvent<HTMLInputElement>) =>
    setForm({ ...form, [key]: event.target.value });

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError('');
    try {
      await api.setup(form);
      await onDone();
    } catch (failure) {
      setError(describe(failure));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="center">
      <form className="card" onSubmit={submit} data-testid="setup-form">
        <h1>التجهيز الأول</h1>
        <p className="muted">شركة واحدة لكل تنصيب، ومدير نظام واحد يبدأ منها.</p>

        <label>اسم الشركة<input data-testid="setup-company" value={form.companyName} onChange={set('companyName')} required /></label>
        <div className="row">
          <label>الدولة<input data-testid="setup-country" value={form.countryCode} onChange={set('countryCode')} required /></label>
          <label>العملة<input data-testid="setup-currency" value={form.currencyCode} onChange={set('currencyCode')} required /></label>
        </div>

        <label>اسم المستخدم للمدير<input data-testid="setup-username" value={form.administratorUserName} onChange={set('administratorUserName')} required /></label>
        <label>الاسم المعروض<input data-testid="setup-display" value={form.administratorDisplayName} onChange={set('administratorDisplayName')} required /></label>
        <label>كلمة المرور<input data-testid="setup-password" type="password" value={form.password} onChange={set('password')} required /></label>
        <label>تأكيد كلمة المرور<input data-testid="setup-confirm" type="password" value={form.confirmPassword} onChange={set('confirmPassword')} required /></label>

        {error && <p className="error" data-testid="setup-error">{error}</p>}
        <button type="submit" data-testid="setup-submit" disabled={busy}>{busy ? 'جارٍ التجهيز…' : 'إنشاء الشركة ومدير النظام'}</button>
      </form>
    </div>
  );
}

function ChangePasswordScreen(
  { displayName, onChanged }: { displayName: string; onChanged: () => Promise<void> },
) {
  const [current, setCurrent] = useState('');
  const [next, setNext] = useState('');
  const [confirm, setConfirm] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    if (next !== confirm) {
      setError('كلمتا المرور الجديدتان غير متطابقتين.');
      return;
    }

    setBusy(true);
    try {
      await api.changePassword(current, next);
      setError('');
      await onChanged();
    } catch (failure) {
      setError(describe(failure));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="center">
      <form className="card" onSubmit={submit} data-testid="change-password-form">
        <h1>تغيير كلمة المرور</h1>
        <p className="muted">
          مرحبًا {displayName}. هذه كلمة مرور مؤقتة، اختر كلمة مرور جديدة قبل أن تبدأ العمل.
        </p>
        {error && <p className="error" data-testid="change-password-error">{error}</p>}
        <label>كلمة المرور الحالية
          <input type="password" data-testid="change-password-current" value={current}
            onChange={(event) => setCurrent(event.target.value)} required />
        </label>
        <label>كلمة المرور الجديدة
          <input type="password" data-testid="change-password-new" value={next}
            onChange={(event) => setNext(event.target.value)} required />
        </label>
        <label>تأكيد كلمة المرور الجديدة
          <input type="password" data-testid="change-password-confirm" value={confirm}
            onChange={(event) => setConfirm(event.target.value)} required />
        </label>
        <button type="submit" data-testid="change-password-submit" disabled={busy}>حفظ ومتابعة</button>
      </form>
    </div>
  );
}

function LoginScreen({ onSignedIn }: { onSignedIn: () => Promise<void> }) {
  const [userName, setUserName] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError('');
    try {
      await api.login(userName, password);
      await onSignedIn();
    } catch (failure) {
      setError(describe(failure));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="center">
      <form className="card" onSubmit={submit} data-testid="login-form">
        <h1>BUNYAN | بُنيان</h1>
        <p className="muted">نظام إداري لشركات المقاولات</p>

        <label>اسم المستخدم<input data-testid="login-username" value={userName} onChange={(e) => setUserName(e.target.value)} required /></label>
        <label>كلمة المرور<input data-testid="login-password" type="password" value={password} onChange={(e) => setPassword(e.target.value)} required /></label>

        {error && <p className="error" data-testid="login-error">{error}</p>}
        <button type="submit" data-testid="login-submit" disabled={busy}>{busy ? 'جارٍ الدخول…' : 'تسجيل الدخول'}</button>
      </form>
    </div>
  );
}

function Shell({ me, onSignedOut, banner }: { me: Me; onSignedOut: () => void; banner: string }) {
  const [screen, setScreen] = useState<Screen>('projects');
  const can = (permission: Permission) => (me.permissions & permission) === permission;

  const tabs: { id: Screen; label: string; permission: Permission }[] = [
    { id: 'projects', label: 'المشروعات', permission: P.ViewAccounting },
    { id: 'certificates', label: 'المستخلصات', permission: P.ViewAccounting },
    { id: 'movements', label: 'الدفعات والمحتجزات', permission: P.ViewAccounting },
    { id: 'purchases', label: 'المشتريات', permission: P.ViewAccounting },
    { id: 'stores', label: 'المخازن', permission: P.ViewAccounting },
    { id: 'payments', label: 'المدفوعات والأرصدة', permission: P.ViewAccounting },
    { id: 'expenses', label: 'المصروفات والنثريات', permission: P.ViewAccounting },
    { id: 'equipment', label: 'المعدات والآليات', permission: P.ViewAccounting },
    { id: 'payroll', label: 'الرواتب والعمالة', permission: P.ViewAccounting },
    { id: 'cheques', label: 'الشيكات والبنوك', permission: P.ViewAccounting },
    { id: 'report', label: 'تكلفة المشروع', permission: P.ViewAccounting },
    { id: 'financial', label: 'التقارير المالية', permission: P.ViewAccounting },
    { id: 'closing', label: 'الإقفال', permission: P.ViewAccounting },
    { id: 'users', label: 'المستخدمون', permission: P.ManageUsers },
    { id: 'roles', label: 'الأدوار والصلاحيات', permission: P.ManageUsers },
    { id: 'audit', label: 'سجل التدقيق', permission: P.ViewAuditLog },
    { id: 'parties', label: 'العملاء والمقاولون', permission: P.ViewAccounting },
    { id: 'accounts', label: 'دليل الحسابات', permission: P.ViewAccounting },
    { id: 'backup', label: 'النسخ الاحتياطي', permission: P.ManageMasterData },
  ];

  const groups: { title: string; ids: Screen[] }[] = [
    { title: 'المشروعات والمستخلصات', ids: ['projects', 'certificates', 'movements'] },
    { title: 'المشتريات والمخازن', ids: ['purchases', 'stores', 'expenses', 'equipment'] },
    { title: 'الأموال والبنوك', ids: ['payments', 'cheques', 'payroll'] },
    { title: 'التقارير والإقفال', ids: ['report', 'financial', 'closing'] },
    { title: 'البيانات الأساسية', ids: ['parties', 'accounts'] },
    { title: 'الإدارة', ids: ['users', 'roles', 'audit', 'backup'] },
  ];

  const allowed = tabs.filter((tab) => can(tab.permission));
  const current = allowed.find((tab) => tab.id === screen) ?? allowed[0];
  const [collapsed, setCollapsed] = useState(() => window.localStorage.getItem('bunyan.rail') === '1');
  const [drawer, setDrawer] = useState(false);

  const toggleRail = () => {
    setCollapsed((value) => {
      window.localStorage.setItem('bunyan.rail', value ? '0' : '1');
      return !value;
    });
  };

  const pick = (id: Screen) => {
    setScreen(id);
    setDrawer(false);
  };

  async function signOut() {
    await api.logout();
    onSignedOut();
  }

  return (
    <div className={`app${collapsed ? ' rail' : ''}${drawer ? ' drawer-open' : ''}`}>
      <aside className="sidebar" data-testid="sidebar">
        <div className="brand">
          <span className="brand-mark">B</span>
          <span className="brand-text">BUNYAN | بُنيان</span>
        </div>

        <button
          type="button"
          className="rail-toggle"
          data-testid="rail-toggle"
          onClick={toggleRail}
          title={collapsed ? 'توسيع القائمة' : 'طيّ القائمة'}
        >
          {collapsed ? '«' : '»'}
        </button>

        <nav data-testid="nav">
          {groups.map((group) => {
            const items = group.ids
              .map((id) => allowed.find((tab) => tab.id === id))
              .filter((tab): tab is { id: Screen; label: string; permission: Permission } => Boolean(tab));
            if (!items.length) return null;
            return (
              <div className="nav-group" key={group.title}>
                <div className="nav-group-title">{group.title}</div>
                {items.map((tab) => (
                  <button
                    key={tab.id}
                    type="button"
                    data-testid={`nav-${tab.id}`}
                    className={`nav-item${screen === tab.id ? ' active' : ''}`}
                    title={tab.label}
                    onClick={() => pick(tab.id)}
                  >
                    <span className="nav-glyph" aria-hidden="true">{tab.label.replace(/^ال/, '').slice(0, 1)}</span>
                    <span className="nav-label">{tab.label}</span>
                  </button>
                ))}
              </div>
            );
          })}
        </nav>
      </aside>

      {drawer && <div className="drawer-overlay" data-testid="drawer-overlay" onClick={() => setDrawer(false)} />}

      <div className="content">
        <div className="topbar">
          <button type="button" className="menu-btn" data-testid="menu-btn" onClick={() => setDrawer(true)}>
            ☰ القائمة
          </button>
          <div className="crumbs" data-testid="crumbs">{current?.label ?? ''}</div>
          <input className="topbar-search" data-testid="topbar-search" placeholder="بحث في الشاشة الحالية…" />
          <span className="who" data-testid="who">{me.displayName}</span>
          <button type="button" data-testid="sign-out" onClick={signOut}>تسجيل الخروج</button>
        </div>

        {banner && <p className="error">{banner}</p>}

        <main>
        {screen === 'projects' && <ProjectsScreen canManage={can(P.ManageMasterData)} />}
        {screen === 'certificates' && (
          <CertificatesScreen
            canManage={can(P.ManageMasterData)}
            canPost={can(P.PostDocuments)}
            canCancel={can(P.CancelDocuments)}
          />
        )}
        {screen === 'movements' && <MovementsScreen canPost={can(P.PostDocuments)} />}
        {screen === 'purchases' && (
          <PurchasesScreen
            canManage={can(P.ManageMasterData)}
            canPost={can(P.PostDocuments)}
            canCancel={can(P.CancelDocuments)}
            canApprove={can(P.ApproveDocuments)}
          />
        )}
        {screen === 'stores' && <StoresScreen canManage={can(P.ManageMasterData)} canPost={can(P.PostDocuments)} />}
        {screen === 'payments' && <PaymentsScreen canPost={can(P.PostDocuments)} />}
        {screen === 'expenses' && <ExpensesScreen canPost={can(P.PostDocuments)} />}
        {screen === 'equipment' && <EquipmentScreen canManage={can(P.ManageMasterData)} canPost={can(P.PostDocuments)} />}
        {screen === 'payroll' && <PayrollScreen canManage={can(P.ManageMasterData)} canPost={can(P.PostDocuments)} />}
        {screen === 'cheques' && <ChequesScreen canPost={can(P.PostDocuments)} />}
        {screen === 'report' && <ProjectReportScreen />}
        {screen === 'financial' && <FinancialReportsScreen />}
        {screen === 'closing' && <ClosingScreen canClose={can(P.CancelDocuments)} />}
        {screen === 'users' && <UsersScreen />}
        {screen === 'roles' && <RolesScreen />}
        {screen === 'audit' && <AuditScreen />}
        {screen === 'parties' && <PartiesScreen canManage={can(P.ManageMasterData)} />}
        {screen === 'accounts' && <AccountsScreen canManage={can(P.ManageMasterData)} />}
        {screen === 'backup' && <BackupScreen />}
        </main>
      </div>
    </div>
  );
}

function ProjectsScreen({ canManage }: { canManage: boolean }) {
  const [projects, setProjects] = useState<Project[]>([]);
  const [error, setError] = useState('');
  const [form, setForm] = useState({ code: '', name: '', clientName: '', contractNumber: '', contractValue: '', startDate: '', customerId: '' });
  const [customers, setCustomers] = useState<Party[]>([]);

  const load = useCallback(async () => {
    try {
      setProjects(await api.projects());
      setCustomers(await api.parties(0));
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  async function create(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.createProject({
        code: form.code, name: form.name, clientName: form.clientName,
        contractNumber: form.contractNumber, contractDate: null,
        contractValue: toMinor(form.contractValue), startDate: form.startDate || null,
        plannedEndDate: null, notes: null, customerId: form.customerId || null,
      });
      setForm({ code: '', name: '', clientName: '', contractNumber: '', contractValue: '', startDate: '', customerId: '' });
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function move(id: string, status: number) {
    try {
      await api.setProjectStatus(id, status);
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  return (
    <section>
      <h2>المشروعات</h2>
      {error && <p className="error" data-testid="projects-error">{error}</p>}

      <table data-testid="projects-table">
        <thead>
          <tr><th>الكود</th><th>المشروع</th><th>العميل</th><th>رقم العقد</th><th>قيمة العقد</th><th>الحالة</th><th>المستندات</th><th /></tr>
        </thead>
        <tbody>
          {projects.map((project) => (
            <tr key={project.id} data-testid={`project-${project.code}`}>
              <td>{project.code}</td>
              <td>{project.name}</td>
              <td>{project.clientName}</td>
              <td>{project.contractNumber}</td>
              <td>{money(project.contractValue)}</td>
              <td>{statusName(project.status)}</td>
              <td>{project.documentCount}</td>
              <td className="actions">
                {canManage && project.status !== 3 && (
                  <>
                    <button onClick={() => move(project.id, 1)}>بدء</button>
                    <button onClick={() => move(project.id, 2)}>إيقاف</button>
                    <button onClick={() => move(project.id, 3)}>إغلاق</button>
                  </>
                )}
              </td>
            </tr>
          ))}
          {projects.length === 0 && <tr><td colSpan={8} className="muted">لا مشروعات بعد.</td></tr>}
        </tbody>
      </table>

      {canManage && (
        <form className="card inline" onSubmit={create} data-testid="project-form">
          <h3>مشروع جديد</h3>
          <div className="row">
            <label>الكود<input data-testid="project-code" value={form.code} onChange={(e) => setForm({ ...form, code: e.target.value })} required /></label>
            <label>الاسم<input data-testid="project-name" value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} required /></label>
          </div>
          <div className="row">
            <label>العميل (نص)<input data-testid="project-client-name" value={form.clientName} onChange={(e) => setForm({ ...form, clientName: e.target.value })} /></label>
            <label>العميل من الدليل
              <select
                data-testid="project-customer"
                value={form.customerId}
                onChange={(e) => {
                  const chosen = customers.find((c) => c.id === e.target.value);
                  setForm({ ...form, customerId: e.target.value, clientName: chosen ? chosen.name : form.clientName });
                }}
              >
                <option value="">— بدون ربط —</option>
                {customers.map((c) => <option key={c.id} value={c.id}>{c.code} — {c.name}</option>)}
              </select>
            </label>
            <label>رقم العقد<input value={form.contractNumber} onChange={(e) => setForm({ ...form, contractNumber: e.target.value })} /></label>
          </div>
          <div className="row">
            <label>قيمة العقد<input data-testid="project-value" value={form.contractValue} onChange={(e) => setForm({ ...form, contractValue: e.target.value })} required /></label>
            <label>تاريخ البداية<input value={form.startDate} onChange={(e) => setForm({ ...form, startDate: e.target.value })} placeholder="2027-02-01" /></label>
          </div>
          <button type="submit" data-testid="project-create">إنشاء</button>
        </form>
      )}
    </section>
  );
}

function UsersScreen() {
  const [users, setUsers] = useState<UserSummary[]>([]);
  const [roles, setRoles] = useState<RoleSummary[]>([]);
  const [error, setError] = useState('');
  const [form, setForm] = useState({ userName: '', displayName: '', password: '', roleId: '' });

  const load = useCallback(async () => {
    try {
      const [nextUsers, nextRoles] = await Promise.all([api.users(), api.roles()]);
      setUsers(nextUsers);
      setRoles(nextRoles);
      setForm((current) => ({ ...current, roleId: current.roleId || (nextRoles[0]?.id ?? '') }));
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  async function create(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.createUser(form);
      setForm({ userName: '', displayName: '', password: '', roleId: roles[0]?.id ?? '' });
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function toggle(user: UserSummary) {
    try {
      await api.setActive(user.id, !user.isActive);
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  return (
    <section>
      <h2>المستخدمون</h2>
      {error && <p className="error" data-testid="users-error">{error}</p>}

      <table data-testid="users-table">
        <thead>
          <tr><th>اسم المستخدم</th><th>الاسم</th><th>الدور</th><th>نشط</th><th>مقفل</th><th /></tr>
        </thead>
        <tbody>
          {users.map((user) => (
            <tr key={user.id} data-testid={`user-${user.userName}`}>
              <td>{user.userName}</td>
              <td>{user.displayName}</td>
              <td>{user.roleName}</td>
              <td>{user.isActive ? 'نعم' : 'لا'}</td>
              <td>{user.isLocked ? 'نعم' : 'لا'}</td>
              <td><button onClick={() => toggle(user)}>{user.isActive ? 'تعطيل' : 'تنشيط'}</button></td>
            </tr>
          ))}
        </tbody>
      </table>

      <form className="card inline" onSubmit={create} data-testid="user-form">
        <h3>مستخدم جديد</h3>
        <div className="row">
          <label>اسم المستخدم<input data-testid="user-username" value={form.userName} onChange={(e) => setForm({ ...form, userName: e.target.value })} required /></label>
          <label>الاسم المعروض<input data-testid="user-display" value={form.displayName} onChange={(e) => setForm({ ...form, displayName: e.target.value })} required /></label>
        </div>
        <div className="row">
          <label>كلمة المرور<input data-testid="user-password" type="password" value={form.password} onChange={(e) => setForm({ ...form, password: e.target.value })} required /></label>
          <label>الدور
            <select data-testid="user-role" value={form.roleId} onChange={(e) => setForm({ ...form, roleId: e.target.value })}>
              {roles.map((role) => <option key={role.id} value={role.id}>{role.name}</option>)}
            </select>
          </label>
        </div>
        <button type="submit" data-testid="user-create">إنشاء</button>
      </form>
    </section>
  );
}

const PERMISSION_FLAGS: { bit: Permission; label: string }[] = [
  { bit: P.ViewAccounting, label: 'عرض الحسابات' },
  { bit: P.PostDocuments, label: 'ترحيل المستندات' },
  { bit: P.CancelDocuments, label: 'إلغاء المستندات' },
  { bit: P.ManageMasterData, label: 'إدارة البيانات الأساسية' },
  { bit: P.ManageUsers, label: 'إدارة المستخدمين' },
  { bit: P.ViewAuditLog, label: 'عرض سجل التدقيق' },
];

function RolesScreen() {
  const [roles, setRoles] = useState<RoleSummary[]>([]);
  const [error, setError] = useState('');
  const [name, setName] = useState('');
  const [permissions, setPermissions] = useState<Permission>(P.ViewAccounting);

  const load = useCallback(async () => {
    try {
      setRoles(await api.roles());
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  function toggleBit(bit: Permission) {
    setPermissions((current) => (current & bit) === bit ? current & ~bit : current | bit);
  }

  async function create(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.createRole({ name, permissions });
      setName('');
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  return (
    <section>
      <h2>الأدوار والصلاحيات</h2>
      {error && <p className="error" data-testid="roles-error">{error}</p>}

      <table data-testid="roles-table">
        <thead><tr><th>الدور</th><th>نظامي</th><th>الصلاحيات</th><th /></tr></thead>
        <tbody>
          {roles.map((role) => (
            <tr key={role.id} data-testid={`role-${role.name}`}>
              <td>{role.name}</td>
              <td>{role.isSystem ? 'نعم' : 'لا'}</td>
              <td>{PERMISSION_FLAGS.filter((flag) => (role.permissions & flag.bit) === flag.bit).map((flag) => flag.label).join('، ')}</td>
              <td>{!role.isSystem && <button onClick={async () => { await api.deleteRole(role.id); await load(); }}>حذف</button>}</td>
            </tr>
          ))}
        </tbody>
      </table>

      <form className="card inline" onSubmit={create} data-testid="role-form">
        <h3>دور جديد</h3>
        <label>اسم الدور<input data-testid="role-name" value={name} onChange={(e) => setName(e.target.value)} required /></label>
        <div className="checks">
          {PERMISSION_FLAGS.map((flag) => (
            <label key={flag.bit} className="check">
              <input
                type="checkbox"
                checked={(permissions & flag.bit) === flag.bit}
                onChange={() => toggleBit(flag.bit)}
              />
              {flag.label}
            </label>
          ))}
        </div>
        <button type="submit" data-testid="role-create">إنشاء</button>
      </form>
    </section>
  );
}

function AuditScreen() {
  const [entries, setEntries] = useState<AuditEntry[]>([]);
  const [error, setError] = useState('');
  const [userName, setUserName] = useState('');

  const load = useCallback(async () => {
    try {
      setEntries(await api.audit(userName || undefined));
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, [userName]);

  useEffect(() => { void load(); }, [load]);

  return (
    <section>
      <h2>سجل التدقيق</h2>
      {error && <p className="error" data-testid="audit-error">{error}</p>}

      <div className="row">
        <label>تصفية باسم المستخدم<input value={userName} onChange={(e) => setUserName(e.target.value)} /></label>
        <button onClick={() => void load()}>تحديث</button>
      </div>

      <table data-testid="audit-table">
        <thead><tr><th>الوقت</th><th>المستخدم</th><th>العملية</th><th>الكيان</th><th>التفاصيل</th></tr></thead>
        <tbody>
          {entries.map((entry) => (
            <tr key={entry.id}>
              <td>{new Date(entry.occurredAtUtc).toLocaleString('ar-EG')}</td>
              <td>{entry.userName}</td>
              <td>{entry.action}</td>
              <td>{entry.entityType}</td>
              <td>{entry.details}</td>
            </tr>
          ))}
          {entries.length === 0 && <tr><td colSpan={5} className="muted">لا قيود بعد.</td></tr>}
        </tbody>
      </table>
    </section>
  );
}

function CertificatesScreen(
  { canManage, canPost, canCancel }: { canManage: boolean; canPost: boolean; canCancel: boolean },
) {
  const [certificates, setCertificates] = useState<Certificate[]>([]);
  const [projects, setProjects] = useState<Project[]>([]);
  const [subcontractors, setSubcontractors] = useState<Party[]>([]);
  const [attachments, setAttachments] = useState<{ certificateId: string; folder: string; files: AttachmentView[] } | null>(null);
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');
  const [form, setForm] = useState({
    projectId: '', kind: '0', payeeName: '', payeePartyId: '',
    periodFrom: '2027-01-01', periodTo: '2027-01-31', retentionPercent: '5', advancePercent: '10', taxPercent: '0',
  });
  const [lines, setLines] = useState<CertificateLineInput[]>([{ description: '', unit: 'م3', quantity: 0, unitPrice: 0 }]);

  const load = useCallback(async () => {
    try {
      const [nextCertificates, nextProjects, nextSubcontractors] = await Promise.all([
        api.certificates(), api.projects(), api.parties(1),
      ]);
      setCertificates(nextCertificates);
      setProjects(nextProjects);
      setSubcontractors(nextSubcontractors);
      setForm((current) => ({ ...current, projectId: current.projectId || (nextProjects[0]?.id ?? '') }));
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  function setLine(index: number, patch: Partial<CertificateLineInput>) {
    setLines(lines.map((line, position) => (position === index ? { ...line, ...patch } : line)));
  }

  async function create(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.createCertificate({
        projectId: form.projectId,
        kind: Number(form.kind),
        payeeName: form.kind === '0' ? '' : form.payeeName,
        payeePartyId: form.kind === '0' || !form.payeePartyId ? null : form.payeePartyId,
        periodFrom: form.periodFrom,
        periodTo: form.periodTo,
        retentionBasisPoints: Math.round(Number(form.retentionPercent) * 100),
        advanceBasisPoints: Math.round(Number(form.advancePercent) * 100),
        taxRateBasisPoints: Math.round(Number(form.taxPercent) * 100),
        notes: null,
        lines: lines.filter((line) => line.description.trim().length > 0)
          .map((line) => ({ ...line, unitPrice: toMinor(String(line.unitPrice)) })),
      });
      setLines([{ description: '', unit: 'م3', quantity: 0, unitPrice: 0 }]);
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function showAttachments(certificate: Certificate) {
    setError('');
    try {
      const result = await api.attachments('Certificate', certificate.id);
      setAttachments({ certificateId: certificate.id, folder: result.folder, files: result.files });
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function reloadAttachments(certificateId: string) {
    const result = await api.attachments('Certificate', certificateId);
    setAttachments({ certificateId, folder: result.folder, files: result.files });
  }

  async function uploadAttachment(file: File | null) {
    if (!file || !attachments) return;
    setError('');
    try {
      await api.uploadAttachment('Certificate', attachments.certificateId, file);
      await reloadAttachments(attachments.certificateId);
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function deleteAttachment(id: string) {
    if (!attachments) return;
    setError('');
    try {
      await api.deleteAttachment(id);
      await reloadAttachments(attachments.certificateId);
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function cancel(certificate: Certificate) {
    const reason = window.prompt('سبب إلغاء المستخلص (مطلوب):');
    if (!reason) return;
    const reversalDate = window.prompt('تاريخ قيد العكس (YYYY-MM-DD):', certificate.periodTo) ?? certificate.periodTo;
    setError(''); setMessage('');
    try {
      await api.cancelCertificate(certificate.id, { reason, reversalDate });
      setMessage(`تم إلغاء المستخلص ${certificate.year}/${certificate.number} بقيد عكسي`);
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function act(action: 'approve' | 'post', id: string) {
    try {
      if (action === 'approve') await api.approveCertificate(id);
      else await api.postCertificate(id);
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  return (
    <section>
      <h2>مستخلصات العملاء</h2>
      <p className="muted">المستخلص هو قلب العمل: قيمة الأعمال ناقص المحتجز والدفعة المقدمة = الصافي المستحق.</p>
      {message && <p data-testid="certificates-message">{message}</p>}
      {error && <p className="error" data-testid="certificates-error">{error}</p>}

      <table data-testid="certificates-table">
        <thead>
          <tr><th>النوع</th><th>الجهة</th><th>المشروع</th><th>الرقم</th><th>الفترة</th><th>قيمة الأعمال</th><th>المحتجز</th><th>الدفعة المقدمة</th><th>الصافي</th><th>الحالة</th><th /></tr>
        </thead>
        <tbody>
          {certificates.map((certificate) => (
            <tr key={certificate.id} data-testid={`certificate-${certificate.year}-${certificate.number}`}>
              <td>{certificateKindName(certificate.kind)}</td>
              <td>{certificate.kind === 0 ? certificate.projectName : certificate.payeeName}</td>
              <td>{certificate.projectCode}</td>
              <td>{certificate.year}/{certificate.number}</td>
              <td>{certificate.periodFrom} ← {certificate.periodTo}</td>
              <td>{money(certificate.grossValue)}</td>
              <td>{money(certificate.retentionValue)}</td>
              <td>{money(certificate.advanceValue)}</td>
              <td>{money(certificate.netValue)}</td>
              <td>{certificateStatusName(certificate.status)}</td>
              <td className="actions">
                {canManage && certificate.status === 0 && (
                  <button data-testid={`certificate-approve-${certificate.year}-${certificate.number}`} onClick={() => act('approve', certificate.id)}>اعتماد</button>
                )}
                {canPost && certificate.status === 1 && (
                  <button data-testid={`certificate-post-${certificate.year}-${certificate.number}`} onClick={() => act('post', certificate.id)}>ترحيل</button>
                )}
                {canCancel && certificate.status !== 3 && (
                  <button
                    data-testid={`certificate-cancel-${certificate.year}-${certificate.number}`}
                    onClick={() => cancel(certificate)}
                  >
                    إلغاء
                  </button>
                )}
                <button
                  data-testid={`certificate-attachments-${certificate.year}-${certificate.number}`}
                  onClick={() => showAttachments(certificate)}
                >
                  مرفقات
                </button>
                <button data-testid={`certificate-print-${certificate.year}-${certificate.number}`} onClick={() => window.open(`/print/certificate/${certificate.id}`, '_blank')}>طباعة</button>
              </td>
            </tr>
          ))}
          {certificates.length === 0 && <tr><td colSpan={11} className="muted">لا مستخلصات بعد.</td></tr>}
        </tbody>
      </table>

      {attachments && (
        <div className="card">
          <h3>مرفقات المستند</h3>
          <p className="muted">مكان الملفات على الجهاز: <code data-testid="attachments-folder">{attachments.folder}</code></p>
          <input
            type="file"
            data-testid="attachment-input"
            onChange={(e) => { void uploadAttachment(e.target.files?.[0] ?? null); e.target.value = ''; }}
          />
          {attachments.files.length === 0 ? (
            <p className="muted" data-testid="attachments-empty">لا مرفقات على هذا المستند.</p>
          ) : (
            <table data-testid="attachments-table">
              <thead><tr><th>الملف</th><th>الحجم</th><th>تاريخ الرفع</th><th /></tr></thead>
              <tbody>
                {attachments.files.map((file) => (
                  <tr key={file.id} data-testid={`attachment-row-${file.fileName}`}>
                    <td><a href={`/api/attachments/${file.id}/file`} target="_blank" rel="noreferrer">{file.fileName}</a></td>
                    <td>{Math.round(file.byteSize / 1024)} ك.ب</td>
                    <td>{file.uploadedAtUtc.slice(0, 16).replace('T', ' ')}</td>
                    <td><button data-testid={`attachment-delete-${file.fileName}`} onClick={() => deleteAttachment(file.id)}>حذف</button></td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </div>
      )}

      {canManage && (
        <form className="card inline" onSubmit={create} data-testid="certificate-form">
          <h3>مستخلص جديد</h3>
          <div className="row">
            <label>نوع المستخلص
              <select data-testid="certificate-kind" value={form.kind} onChange={(e) => setForm({ ...form, kind: e.target.value })}>
                <option value="0">مستخلص عميل</option>
                <option value="1">مستخلص مقاول فرعي</option>
                <option value="2">مستخلص عمالة</option>
              </select>
            </label>
            {form.kind !== '0' && (
              <>
                <label>اسم المقاول / جهة العمالة
                  <input data-testid="certificate-payee" value={form.payeeName} onChange={(e) => setForm({ ...form, payeeName: e.target.value })} />
                </label>
                <label>المقاول من الدليل
                  <select
                    data-testid="certificate-payee-party"
                    value={form.payeePartyId}
                    onChange={(e) => {
                      const chosen = subcontractors.find((c) => c.id === e.target.value);
                      setForm({ ...form, payeePartyId: e.target.value, payeeName: chosen ? chosen.name : form.payeeName });
                    }}
                  >
                    <option value="">— بدون ربط —</option>
                    {subcontractors.map((c) => <option key={c.id} value={c.id}>{c.code} — {c.name}</option>)}
                  </select>
                </label>
              </>
            )}
          </div>
          <div className="row">
            <label>المشروع
              <select data-testid="certificate-project" value={form.projectId} onChange={(e) => setForm({ ...form, projectId: e.target.value })}>
                {projects.map((project) => <option key={project.id} value={project.id}>{project.code} — {project.name}</option>)}
              </select>
            </label>
            <label>من تاريخ<input data-testid="certificate-from" value={form.periodFrom} onChange={(e) => setForm({ ...form, periodFrom: e.target.value })} /></label>
          </div>
          <div className="row">
            <label>إلى تاريخ<input data-testid="certificate-to" value={form.periodTo} onChange={(e) => setForm({ ...form, periodTo: e.target.value })} /></label>
            <label>نسبة المحتجز ٪<input data-testid="certificate-retention" value={form.retentionPercent} onChange={(e) => setForm({ ...form, retentionPercent: e.target.value })} /></label>
          </div>
          <label>نسبة استرداد الدفعة المقدمة ٪<input data-testid="certificate-advance" value={form.advancePercent} onChange={(e) => setForm({ ...form, advancePercent: e.target.value })} /></label>
          <label>نسبة الضريبة ٪<input data-testid="certificate-tax" value={form.taxPercent} onChange={(e) => setForm({ ...form, taxPercent: e.target.value })} /></label>

          <h4>البنود</h4>
          {lines.map((line, index) => (
            <div className="row" key={index}>
              <label>الوصف<input data-testid={`line-description-${index}`} value={line.description} onChange={(e) => setLine(index, { description: e.target.value })} /></label>
              <label>الكمية<input data-testid={`line-quantity-${index}`} value={line.quantity} onChange={(e) => setLine(index, { quantity: Number(e.target.value) })} /></label>
              <label>سعر الوحدة<input data-testid={`line-price-${index}`} value={line.unitPrice} onChange={(e) => setLine(index, { unitPrice: Number(e.target.value) })} /></label>
            </div>
          ))}
          <div className="actions">
            <button type="button" onClick={() => setLines([...lines, { description: '', unit: 'م3', quantity: 0, unitPrice: 0 }])}>بند إضافي</button>
            <button type="submit" data-testid="certificate-create">إنشاء المستخلص</button>
          </div>
        </form>
      )}
    </section>
  );
}

function MovementsScreen({ canPost }: { canPost: boolean }) {
  const [movements, setMovements] = useState<FinanceMovement[]>([]);
  const [balances, setBalances] = useState<MovementBalance[]>([]);
  const [projects, setProjects] = useState<Project[]>([]);
  const [error, setError] = useState('');
  const [form, setForm] = useState({ projectId: '', type: '0', partyName: '', movementDate: '2027-01-15', amount: '' });

  const load = useCallback(async () => {
    try {
      const [nextMovements, nextBalances, nextProjects] = await Promise.all([
        api.movements(), api.movementBalances(), api.projects(),
      ]);
      setMovements(nextMovements);
      setBalances(nextBalances);
      setProjects(nextProjects);
      setForm((current) => ({ ...current, projectId: current.projectId || (nextProjects[0]?.id ?? '') }));
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  async function create(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.createMovement({
        projectId: form.projectId,
        type: Number(form.type),
        partyName: form.partyName,
        movementDate: form.movementDate,
        amount: toMinor(form.amount),
        notes: null,
      });
      setForm({ ...form, partyName: '', amount: '' });
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  return (
    <section>
      <h2>الدفعات المقدمة والمحتجزات</h2>
      <p className="muted">كل حركة تُرحَّل فورًا بقيد: ما ورد من العميل يزيد النقدية والتزامًا، وما دُفع للمقاول ينقصها ويحرّك أصلًا.</p>
      {error && <p className="error" data-testid="movements-error">{error}</p>}

      <table data-testid="movements-table">
        <thead><tr><th>التاريخ</th><th>النوع</th><th>الجهة</th><th>المشروع</th><th>المبلغ</th></tr></thead>
        <tbody>
          {movements.map((movement) => (
            <tr key={movement.id}>
              <td>{movement.movementDate}</td>
              <td>{MOVEMENT_NAMES[movement.type]}</td>
              <td>{movement.partyName}</td>
              <td>{movement.projectCode}</td>
              <td>{money(movement.amount)}</td>
            </tr>
          ))}
          {movements.length === 0 && <tr><td colSpan={5} className="muted">لا حركات بعد.</td></tr>}
        </tbody>
      </table>

      <h3>الأرصدة</h3>
      <table data-testid="balances-table">
        <thead><tr><th>المشروع</th><th>الجهة</th><th>النوع</th><th>الإجمالي</th><th>عدد الحركات</th></tr></thead>
        <tbody>
          {balances.map((balance, index) => (
            <tr key={index}>
              <td>{balance.projectCode}</td>
              <td>{balance.partyName}</td>
              <td>{MOVEMENT_NAMES[balance.type]}</td>
              <td>{money(balance.total)}</td>
              <td>{balance.count}</td>
            </tr>
          ))}
          {balances.length === 0 && <tr><td colSpan={5} className="muted">لا أرصدة بعد.</td></tr>}
        </tbody>
      </table>

      {canPost && (
        <form className="card inline" onSubmit={create} data-testid="movement-form">
          <h3>حركة جديدة</h3>
          <div className="row">
            <label>المشروع
              <select data-testid="movement-project" value={form.projectId} onChange={(e) => setForm({ ...form, projectId: e.target.value })}>
                {projects.map((project) => <option key={project.id} value={project.id}>{project.code} — {project.name}</option>)}
              </select>
            </label>
            <label>النوع
              <select data-testid="movement-type" value={form.type} onChange={(e) => setForm({ ...form, type: e.target.value })}>
                {MOVEMENT_NAMES.map((name, index) => <option key={index} value={String(index)}>{name}</option>)}
              </select>
            </label>
          </div>
          <div className="row">
            <label>الجهة<input data-testid="movement-party" value={form.partyName} onChange={(e) => setForm({ ...form, partyName: e.target.value })} required /></label>
            <label>المبلغ<input data-testid="movement-amount" value={form.amount} onChange={(e) => setForm({ ...form, amount: e.target.value })} required /></label>
          </div>
          <label>التاريخ<input data-testid="movement-date" value={form.movementDate} onChange={(e) => setForm({ ...form, movementDate: e.target.value })} /></label>
          <button type="submit" data-testid="movement-create">تسجيل الحركة</button>
        </form>
      )}
    </section>
  );
}

function ProjectReportScreen() {
  const [rows, setRows] = useState<ProjectProfit[]>([]);
  const [error, setError] = useState('');

  useEffect(() => {
    (async () => {
      try {
        setRows(await api.projectReport());
      } catch (failure) {
        setError(describe(failure));
      }
    })();
  }, []);

  return (
    <section>
      <h2>تكلفة المشروع مقابل المستخلص</h2>
      <p className="muted">
        الإيراد والتكلفة من القيود المرحّلة على حسابات الإيراد والتكلفة، مجمَّعة بالمشروع:
        مقاولون، مواد مصروفة من المخزن، عمالة، معدات، ومصروفات. المواد في المخزن ليست تكلفة حتى تُصرف على المشروع.
      </p>
      {error && <p className="error" data-testid="report-error">{error}</p>}

      <table data-testid="report-table">
        <thead>
          <tr>
            <th>المشروع</th><th>قيمة العقد</th><th>إيراد معتمد</th><th>مقاولون</th>
            <th>مواد</th><th>عمالة</th><th>معدات</th><th>مصروفات</th>
            <th>إجمالي التكلفة</th><th>الهامش</th><th>محتجز لدى العميل</th><th>مقدمات</th>
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <tr key={row.projectId} data-testid={`report-${row.projectCode}`}>
              <td>{row.projectCode} — {row.projectName}</td>
              <td>{money(row.contractValue)}</td>
              <td>{money(row.certifiedRevenue)}</td>
              <td>{money(row.subcontractorCost)}</td>
              <td>{money(row.materialsCost)}</td>
              <td>{money(row.labourCost)}</td>
              <td>{money(row.equipmentCost)}</td>
              <td>{money(row.otherCost)}</td>
              <td>{money(row.totalCost)}</td>
              <td>{money(row.grossMargin)}</td>
              <td>{money(row.retentionHeldByClient)}</td>
              <td>{money(row.advancesReceivedFromClient)}</td>
            </tr>
          ))}
          {rows.length === 0 && <tr><td colSpan={12} className="muted">لا مشروعات بعد.</td></tr>}
        </tbody>
      </table>
    </section>
  );
}

function PurchasesScreen(
  { canManage, canPost, canCancel, canApprove }:
  { canManage: boolean; canPost: boolean; canCancel: boolean; canApprove: boolean },
) {
  const [invoices, setInvoices] = useState<PurchaseInvoice[]>([]);
  const [suppliers, setSuppliers] = useState<Supplier[]>([]);
  const [projects, setProjects] = useState<Project[]>([]);
  const [error, setError] = useState('');
  const [supplierForm, setSupplierForm] = useState({ code: '', name: '', phone: '' });
  const [policy, setPolicy] = useState<ApprovalPolicy | null>(null);
  const [form, setForm] = useState({
    supplierId: '', projectId: '', invoiceDate: '2027-01-20',
    description: '', unit: 'طن', quantity: '1', unitPrice: '', taxPercent: '0',
  });

  const load = useCallback(async () => {
    try {
      const [nextInvoices, nextSuppliers, nextProjects, nextPolicy] = await Promise.all([
        api.purchases(), api.suppliers(), api.projects(), api.approvalPolicy(),
      ]);
      setInvoices(nextInvoices);
      setSuppliers(nextSuppliers);
      setProjects(nextProjects);
      setPolicy(nextPolicy);
      setForm((current) => ({
        ...current,
        supplierId: current.supplierId || (nextSuppliers[0]?.id ?? ''),
        projectId: current.projectId || (nextProjects[0]?.id ?? ''),
      }));
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  async function cancelInvoice(invoice: PurchaseInvoice) {
    const reason = window.prompt('سبب إلغاء الفاتورة (مطلوب):');
    if (!reason) return;
    const reversalDate = window.prompt('تاريخ قيد العكس (YYYY-MM-DD):', invoice.invoiceDate) ?? invoice.invoiceDate;
    setError('');
    try {
      await api.cancelPurchase(invoice.id, { reason, reversalDate });
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function savePolicy(next: ApprovalPolicy) {
    setError('');
    setPolicy(next);   // تحديث فوري في الشاشة، ثم يُثبَّت على الخادم
    try {
      setPolicy(await api.saveApprovalPolicy(next));
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function approveInvoice(id: string) {
    setError('');
    try {
      await api.approvePurchase(id);
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function rejectInvoice(id: string) {
    const reason = window.prompt('سبب الرفض (مطلوب):');
    if (!reason) return;
    setError('');
    try {
      await api.rejectPurchase(id, reason);
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function createSupplier(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.createSupplier({ ...supplierForm, taxNumber: null });
      setSupplierForm({ code: '', name: '', phone: '' });
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function createInvoice(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.createPurchase({
        supplierId: form.supplierId,
        projectId: form.projectId,
        invoiceDate: form.invoiceDate,
        supplierReference: null,
        notes: null,
        lines: [{
          description: form.description, unit: form.unit,
          quantity: Number(form.quantity), unitPrice: toMinor(form.unitPrice),
        }],
        taxRateBasisPoints: Math.round(Number(form.taxPercent) * 100),
      });
      setForm({ ...form, description: '', quantity: '1', unitPrice: '' });
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function post(id: string) {
    try {
      await api.postPurchase(id);
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  return (
    <section>
      <h2>المشتريات والمواد</h2>
      <p className="muted">فاتورة مورد على مشروع: تُرحَّل بقيد يزيد تكلفة المواد ويُنشئ مستحقًا للمورد.</p>
      {error && <p className="error" data-testid="purchases-error">{error}</p>}

      {policy && (
        <div className="card">
          <h3>سياسة الاعتماد</h3>
          <div className="row">
            <label>
              <input
                type="checkbox"
                data-testid="policy-purchases-require"
                checked={policy.purchasesRequireApproval}
                disabled={!canManage}
                onChange={(e) => savePolicy({ ...policy, purchasesRequireApproval: e.target.checked })}
              />
              فواتير المشتريات تحتاج اعتمادًا قبل الترحيل
            </label>
            <label>من مبلغ
              <input
                data-testid="policy-purchase-threshold"
                defaultValue={String(policy.purchaseThreshold / 100)}
                disabled={!canManage}
                onBlur={(e) => savePolicy({ ...policy, purchaseThreshold: toMinor(e.target.value) })}
              />
            </label>
            <label>
              <input
                type="checkbox"
                data-testid="policy-prevent-self"
                checked={policy.preventSelfApproval}
                disabled={!canManage}
                onChange={(e) => savePolicy({ ...policy, preventSelfApproval: e.target.checked })}
              />
              منع اعتماد المستخدم لمستنده
            </label>
          </div>
          <p className="muted">
            منع الاعتماد الذاتي مطفأ افتراضيًا حتى لا تُقفل شركة صغيرة نفسها خارج الترحيل؛
            وحين يُشغَّل، كل اعتماد ذاتي يُسجَّل في سجل التدقيق.
          </p>
        </div>
      )}

      <table data-testid="purchases-table">
        <thead><tr><th>التاريخ</th><th>المورد</th><th>المشروع</th><th>الإجمالي</th><th>الحالة</th><th /></tr></thead>
        <tbody>
          {invoices.map((invoice) => (
            <tr key={invoice.id} data-testid={`purchase-${invoice.invoiceDate}-${invoice.supplierName}`}>
              <td>{invoice.invoiceDate}</td>
              <td>{invoice.supplierName}</td>
              <td>{invoice.projectCode}</td>
              <td>{money(invoice.total)}</td>
              <td>{PURCHASE_STATUS[invoice.status]}</td>
              <td className="actions">
                {canApprove && invoice.status === 0 && (
                  <>
                    <button data-testid={`purchase-approve-${invoice.invoiceDate}-${invoice.supplierName}`} onClick={() => approveInvoice(invoice.id)}>
                      اعتماد
                    </button>
                    <button data-testid={`purchase-reject-${invoice.invoiceDate}-${invoice.supplierName}`} onClick={() => rejectInvoice(invoice.id)}>
                      رفض
                    </button>
                  </>
                )}
                {canPost && (invoice.status === 0 || invoice.status === 3) && (
                  <button data-testid={`purchase-post-${invoice.invoiceDate}-${invoice.supplierName}`} onClick={() => post(invoice.id)}>ترحيل</button>
                )}
                {canCancel && invoice.status !== 2 && (
                  <button
                    data-testid={`purchase-cancel-${invoice.invoiceDate}-${invoice.supplierName}`}
                    onClick={() => cancelInvoice(invoice)}
                  >
                    إلغاء
                  </button>
                )}
                <button onClick={() => window.open(`/print/purchase/${invoice.id}`, '_blank')}>طباعة</button>
              </td>
            </tr>
          ))}
          {invoices.length === 0 && <tr><td colSpan={6} className="muted">لا فواتير بعد.</td></tr>}
        </tbody>
      </table>

      {canManage && (
        <>
          <form className="card inline" onSubmit={createSupplier} data-testid="supplier-form">
            <h3>مورد جديد</h3>
            <div className="row">
              <label>الكود<input data-testid="supplier-code" value={supplierForm.code} onChange={(e) => setSupplierForm({ ...supplierForm, code: e.target.value })} required /></label>
              <label>الاسم<input data-testid="supplier-name" value={supplierForm.name} onChange={(e) => setSupplierForm({ ...supplierForm, name: e.target.value })} required /></label>
            </div>
            <button type="submit" data-testid="supplier-create">إضافة المورد</button>
          </form>

          <form className="card inline" onSubmit={createInvoice} data-testid="purchase-form">
            <h3>فاتورة مشتريات</h3>
            <div className="row">
              <label>المورد
                <select data-testid="purchase-supplier" value={form.supplierId} onChange={(e) => setForm({ ...form, supplierId: e.target.value })}>
                  {suppliers.map((supplier) => <option key={supplier.id} value={supplier.id}>{supplier.code} — {supplier.name}</option>)}
                </select>
              </label>
              <label>المشروع
                <select data-testid="purchase-project" value={form.projectId} onChange={(e) => setForm({ ...form, projectId: e.target.value })}>
                  {projects.map((project) => <option key={project.id} value={project.id}>{project.code} — {project.name}</option>)}
                </select>
              </label>
            </div>
            <div className="row">
              <label>البند<input data-testid="purchase-description" value={form.description} onChange={(e) => setForm({ ...form, description: e.target.value })} required /></label>
              <label>الكمية<input data-testid="purchase-quantity" value={form.quantity} onChange={(e) => setForm({ ...form, quantity: e.target.value })} /></label>
            </div>
            <div className="row">
              <label>سعر الوحدة<input data-testid="purchase-price" value={form.unitPrice} onChange={(e) => setForm({ ...form, unitPrice: e.target.value })} required /></label>
              <label>التاريخ<input data-testid="purchase-date" value={form.invoiceDate} onChange={(e) => setForm({ ...form, invoiceDate: e.target.value })} /></label>
              <label>نسبة الضريبة ٪<input data-testid="purchase-tax" value={form.taxPercent} onChange={(e) => setForm({ ...form, taxPercent: e.target.value })} /></label>
            </div>
            <button type="submit" data-testid="purchase-create">إنشاء الفاتورة</button>
          </form>
        </>
      )}
    </section>
  );
}

function StoresScreen({ canManage, canPost }: { canManage: boolean; canPost: boolean }) {
  const [items, setItems] = useState<StoreItem[]>([]);
  const [documents, setDocuments] = useState<StoreDocument[]>([]);
  const [projects, setProjects] = useState<Project[]>([]);
  const [error, setError] = useState('');
  const [itemForm, setItemForm] = useState({ code: '', name: '', unit: 'شيكارة' });
  const [form, setForm] = useState({ kind: '0', itemId: '', projectId: '', quantity: '1', unitCost: '' });

  const load = useCallback(async () => {
    try {
      const [nextItems, nextDocuments, nextProjects] = await Promise.all([
        api.storeItems(), api.storeDocuments(), api.projects(),
      ]);
      setItems(nextItems);
      setDocuments(nextDocuments);
      setProjects(nextProjects);
      setForm((current) => ({
        ...current,
        itemId: current.itemId || (nextItems[0]?.id ?? ''),
        projectId: current.projectId || (nextProjects[0]?.id ?? ''),
      }));
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  async function createItem(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.createStoreItem(itemForm);
      setItemForm({ code: '', name: '', unit: 'شيكارة' });
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function createDocument(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.createStoreDocument({
        kind: Number(form.kind),
        projectId: form.kind === '1' ? form.projectId : null,
        supplierId: null,
        documentDate: '2027-01-15',
        notes: null,
        lines: [{ itemId: form.itemId, quantity: Number(form.quantity), unitCost: toMinor(form.unitCost || '0') }],
      });
      setForm({ ...form, quantity: '1', unitCost: '' });
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function post(id: string) {
    try {
      await api.postStoreDocument(id);
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  return (
    <section>
      <h2>المخازن والصرف على المشروع</h2>
      <p className="muted">التوريد يزيد الرصيد ويُحدّث متوسط التكلفة، والصرف يُخرج منه بالمتوسط ويُحمّل تكلفة المواد على المشروع.</p>
      {error && <p className="error" data-testid="stores-error">{error}</p>}

      <table data-testid="items-table">
        <thead><tr><th>الكود</th><th>الصنف</th><th>الوحدة</th><th>الرصيد</th><th>متوسط التكلفة</th></tr></thead>
        <tbody>
          {items.map((item) => (
            <tr key={item.id} data-testid={`item-${item.code}`}>
              <td>{item.code}</td>
              <td>{item.name}</td>
              <td>{item.unit}</td>
              <td>{item.quantityOnHand}</td>
              <td>{money(item.averageCost)}</td>
            </tr>
          ))}
          {items.length === 0 && <tr><td colSpan={5} className="muted">لا أصناف بعد.</td></tr>}
        </tbody>
      </table>

      <h3>حركات المخزن</h3>
      <table data-testid="store-documents-table">
        <thead><tr><th>التاريخ</th><th>النوع</th><th>المشروع</th><th>الإجمالي</th><th>الحالة</th><th /></tr></thead>
        <tbody>
          {documents.map((document) => (
            <tr key={document.id} data-testid={`store-document-${document.kind}-${document.id}`}>
              <td>{document.documentDate}</td>
              <td>{STORE_KINDS[document.kind]}</td>
              <td>{document.projectCode ?? '—'}</td>
              <td>{money(document.total)}</td>
              <td>{STORE_STATUS[document.status]}</td>
              <td className="actions">
                {canPost && document.status === 0 && <button onClick={() => post(document.id)}>ترحيل</button>}
              </td>
            </tr>
          ))}
          {documents.length === 0 && <tr><td colSpan={6} className="muted">لا حركات بعد.</td></tr>}
        </tbody>
      </table>

      {canManage && (
        <>
          <form className="card inline" onSubmit={createItem} data-testid="item-form">
            <h3>صنف جديد</h3>
            <div className="row">
              <label>الكود<input data-testid="item-code" value={itemForm.code} onChange={(e) => setItemForm({ ...itemForm, code: e.target.value })} required /></label>
              <label>الاسم<input data-testid="item-name" value={itemForm.name} onChange={(e) => setItemForm({ ...itemForm, name: e.target.value })} required /></label>
            </div>
            <label>الوحدة<input data-testid="item-unit" value={itemForm.unit} onChange={(e) => setItemForm({ ...itemForm, unit: e.target.value })} /></label>
            <button type="submit" data-testid="item-create">إضافة الصنف</button>
          </form>

          <form className="card inline" onSubmit={createDocument} data-testid="store-form">
            <h3>حركة مخزنية</h3>
            <div className="row">
              <label>النوع
                <select data-testid="store-kind" value={form.kind} onChange={(e) => setForm({ ...form, kind: e.target.value })}>
                  <option value="0">توريد</option>
                  <option value="1">صرف على مشروع</option>
                </select>
              </label>
              <label>الصنف
                <select data-testid="store-item" value={form.itemId} onChange={(e) => setForm({ ...form, itemId: e.target.value })}>
                  {items.map((item) => <option key={item.id} value={item.id}>{item.code} — {item.name}</option>)}
                </select>
              </label>
            </div>
            {form.kind === '1' && (
              <label>المشروع
                <select data-testid="store-project" value={form.projectId} onChange={(e) => setForm({ ...form, projectId: e.target.value })}>
                  {projects.map((project) => <option key={project.id} value={project.id}>{project.code} — {project.name}</option>)}
                </select>
              </label>
            )}
            <div className="row">
              <label>الكمية<input data-testid="store-quantity" value={form.quantity} onChange={(e) => setForm({ ...form, quantity: e.target.value })} /></label>
              <label>سعر الوحدة (للتوريد)<input data-testid="store-cost" value={form.unitCost} onChange={(e) => setForm({ ...form, unitCost: e.target.value })} /></label>
            </div>
            <button type="submit" data-testid="store-create">تسجيل الحركة</button>
          </form>
        </>
      )}
    </section>
  );
}

function PaymentsScreen({ canPost }: { canPost: boolean }) {
  const [payments, setPayments] = useState<Payment[]>([]);
  const [balances, setBalances] = useState<PayeeBalance[]>([]);
  const [projects, setProjects] = useState<Project[]>([]);
  const [error, setError] = useState('');
  const [form, setForm] = useState({
    partyName: '', projectId: '', paymentDate: '2027-01-25', amount: '', method: '1', reference: '',
  });
  const [openDocuments, setOpenDocuments] = useState<OpenDocument[]>([]);
  const [allocationAmounts, setAllocationAmounts] = useState<Record<string, string>>({});
  const [allocationPanel, setAllocationPanel] = useState<{ partyName: string; rows: PaymentAllocationView[] } | null>(null);

  const load = useCallback(async () => {
    try {
      const [nextPayments, nextBalances, nextProjects] = await Promise.all([
        api.payments(), api.paymentBalances(), api.projects(),
      ]);
      setPayments(nextPayments);
      setBalances(nextBalances);
      setProjects(nextProjects);
      setForm((current) => ({ ...current, projectId: current.projectId || (nextProjects[0]?.id ?? '') }));
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  async function showAllocations(payment: Payment) {
    setError('');
    try {
      const rows = await api.allocations(payment.id);
      setAllocationPanel({ partyName: payment.partyName, rows });
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function refreshAllocations(partyName: string) {
    if (allocationPanel) {
      const rows = allocationPanel.rows.length > 0
        ? await api.allocations(allocationPanel.rows[0].paymentId)
        : [];
      setAllocationPanel({ partyName, rows });
    }
    if (openDocuments.length > 0) setOpenDocuments(await api.openDocuments(partyName));
  }

  async function saveAllocation(row: PaymentAllocationView, amount: string) {
    setError('');
    try {
      await api.updateAllocation(row.id, toMinor(amount));
      await refreshAllocations(allocationPanel?.partyName ?? '');
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function releaseAllocation(row: PaymentAllocationView) {
    setError('');
    try {
      await api.releaseAllocation(row.id);
      await refreshAllocations(allocationPanel?.partyName ?? '');
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function showOpenDocuments() {
    setError('');
    try {
      setOpenDocuments(await api.openDocuments(form.partyName));
      setAllocationAmounts({});
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function create(event: React.FormEvent) {
    event.preventDefault();
    try {
      const allocations = openDocuments
        .filter((document) => Number(allocationAmounts[document.documentId] ?? 0) > 0)
        .map((document) => ({
          documentId: document.documentId,
          kind: document.kind,
          amount: toMinor(allocationAmounts[document.documentId]),
        }));

      await api.createPayment({
        partyName: form.partyName,
        projectId: form.projectId || null,
        paymentDate: form.paymentDate,
        amount: toMinor(form.amount),
        method: Number(form.method),
        reference: form.reference || null,
        notes: null,
        allocations: allocations.length > 0 ? allocations : null,
      });
      // بعد الحفظ: لو لوحة المستندات المفتوحة مفتوحة تُحدَّث فورًا، فيرى المستخدم ما تخصّص وما تبقّى.
      const paidParty = form.partyName;
      setForm({ ...form, partyName: '', amount: '', reference: '' });
      setAllocationAmounts({});
      setOpenDocuments(openDocuments.length > 0 ? await api.openDocuments(paidParty) : []);
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  return (
    <section>
      <h2>المدفوعات وأرصدة الموردين والمقاولين</h2>
      <p className="muted">الرصيد = ما استحق من مشتريات ومستخلصات − ما دُفع. السداد يُقيَّد دائنون مدين / نقدية أو بنك دائن.</p>
      {error && <p className="error" data-testid="payments-error">{error}</p>}

      <table data-testid="balances-table-payments">
        <thead><tr><th>الجهة</th><th>مشتريات</th><th>مستخلصات</th><th>مدفوع</th><th>الباقي</th><th>محتجز</th><th /></tr></thead>
        <tbody>
          {balances.map((balance) => (
            <tr key={balance.partyName} data-testid={`balance-${balance.partyName}`}>
              <td>{balance.partyName}</td>
              <td>{money(balance.purchases)}</td>
              <td>{money(balance.certificatesNet)}</td>
              <td>{money(balance.paid)}</td>
              <td>{money(balance.outstanding)}</td>
              <td>{money(balance.retentionHeld)}</td>
              <td>
                <button
                  data-testid={`balance-print-${balance.partyName}`}
                  onClick={() => window.open(`/print/statement?partyName=${encodeURIComponent(balance.partyName)}`, '_blank')}
                >
                  طباعة كشف
                </button>
              </td>
            </tr>
          ))}
          {balances.length === 0 && <tr><td colSpan={7} className="muted">لا أرصدة بعد.</td></tr>}
        </tbody>
      </table>

      {openDocuments.length > 0 && (
        <div className="card">
          <h3>تخصيص الدفعة على مستندات {form.partyName}</h3>
          <table data-testid="open-documents-table">
            <thead><tr><th>المستند</th><th>التاريخ</th><th>الإجمالي</th><th>المخصص</th><th>المتبقي</th><th>تخصيص الآن</th></tr></thead>
            <tbody>
              {openDocuments.map((document) => (
                <tr key={document.documentId} data-testid={`open-document-${document.reference}`}>
                  <td>{document.reference}</td>
                  <td>{document.date}</td>
                  <td>{money(document.total)}</td>
                  <td>{money(document.allocated)}</td>
                  <td>{money(document.remaining)}</td>
                  <td>
                    <input
                      data-testid={`allocation-${document.reference}`}
                      value={allocationAmounts[document.documentId] ?? ''}
                      onChange={(e) => setAllocationAmounts({ ...allocationAmounts, [document.documentId]: e.target.value })}
                    />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <h3>المدفوعات</h3>
      <table data-testid="payments-table">
        <thead><tr><th>التاريخ</th><th>الجهة</th><th>المبلغ</th><th>الطريقة</th><th>مرجع</th><th /></tr></thead>
        <tbody>
          {payments.map((payment) => (
            <tr key={payment.id}>
              <td>{payment.paymentDate}</td>
              <td>{payment.partyName}</td>
              <td>{money(payment.amount)}</td>
              <td>{payment.method === 0 ? 'نقدية' : 'بنك'}</td>
              <td>{payment.reference ?? '—'}</td>
              <td>
                <button data-testid={`payment-allocations-${payment.id}`} onClick={() => showAllocations(payment)}>
                  تخصيصات
                </button>
                <button onClick={() => window.open(`/print/payment/${payment.id}`, '_blank')}>طباعة</button>
              </td>
            </tr>
          ))}
          {payments.length === 0 && <tr><td colSpan={6} className="muted">لا مدفوعات بعد.</td></tr>}
        </tbody>
      </table>

      {allocationPanel && (
        <div className="card">
          <h3>تخصيصات دفعات {allocationPanel.partyName}</h3>
          {allocationPanel.rows.length === 0 ? (
            <p className="muted" data-testid="allocations-empty">لا تخصيصات على هذه الدفعة.</p>
          ) : (
            <table data-testid="allocations-table">
              <thead><tr><th>المستند</th><th>المبلغ</th><th>إجمالي المستند</th><th>المخصص كله</th><th /></tr></thead>
              <tbody>
                {allocationPanel.rows.map((row) => (
                  <tr key={row.id} data-testid={`allocation-row-${row.reference}`}>
                    <td>{row.reference}</td>
                    <td>
                      <input
                        data-testid={`allocation-edit-${row.reference}`}
                        defaultValue={String(row.amount / 100)}
                        onBlur={(e) => saveAllocation(row, e.target.value)}
                      />
                    </td>
                    <td>{money(row.documentTotal)}</td>
                    <td>{money(row.documentAllocatedTotal)}</td>
                    <td>
                      <button data-testid={`allocation-release-${row.reference}`} onClick={() => releaseAllocation(row)}>
                        فك التخصيص
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </div>
      )}

      {canPost && (
        <form className="card inline" onSubmit={create} data-testid="payment-form">
          <h3>سداد جديد</h3>
          <div className="row">
            <label>الجهة<input data-testid="payment-party" value={form.partyName} onChange={(e) => setForm({ ...form, partyName: e.target.value })} required /></label>
            <label>المشروع
              <select data-testid="payment-project" value={form.projectId} onChange={(e) => setForm({ ...form, projectId: e.target.value })}>
                <option value="">بدون مشروع</option>
                {projects.map((project) => <option key={project.id} value={project.id}>{project.code} — {project.name}</option>)}
              </select>
            </label>
          </div>
          <div className="row">
            <label>المبلغ<input data-testid="payment-amount" value={form.amount} onChange={(e) => setForm({ ...form, amount: e.target.value })} required /></label>
            <label>الطريقة
              <select data-testid="payment-method" value={form.method} onChange={(e) => setForm({ ...form, method: e.target.value })}>
                <option value="1">بنك</option>
                <option value="0">نقدية</option>
              </select>
            </label>
          </div>
          <label>مرجع<input data-testid="payment-reference" value={form.reference} onChange={(e) => setForm({ ...form, reference: e.target.value })} /></label>
          <button type="button" data-testid="payment-open-documents" onClick={showOpenDocuments}>
            عرض المستندات المفتوحة
          </button>
          <button type="submit" data-testid="payment-create">تسجيل السداد</button>
        </form>
      )}
    </section>
  );
}

function ExpensesScreen({ canPost }: { canPost: boolean }) {
  const [expenses, setExpenses] = useState<Expense[]>([]);
  const [totals, setTotals] = useState<ExpenseTotal[]>([]);
  const [projects, setProjects] = useState<Project[]>([]);
  const [error, setError] = useState('');
  const [form, setForm] = useState({
    projectId: '', category: '0', expenseDate: '2027-01-18', description: '', amount: '', method: '0',
  });

  const load = useCallback(async () => {
    try {
      const [nextExpenses, nextTotals, nextProjects] = await Promise.all([
        api.expenses(), api.expenseTotals(), api.projects(),
      ]);
      setExpenses(nextExpenses);
      setTotals(nextTotals);
      setProjects(nextProjects);
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  async function create(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.createExpense({
        projectId: form.projectId || null,
        category: Number(form.category),
        expenseDate: form.expenseDate,
        description: form.description,
        amount: toMinor(form.amount),
        method: Number(form.method),
        reference: null,
        notes: null,
      });
      setForm({ ...form, description: '', amount: '' });
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  return (
    <section>
      <h2>المصروفات والنثريات</h2>
      <p className="muted">كل مصروف يُقيَّد على حساب تصنيفه مدينًا، ونقدية أو بنك دائنًا؛ والنثريات هي المصروفات النقدية.</p>
      {error && <p className="error" data-testid="expenses-error">{error}</p>}

      <table data-testid="expense-totals-table">
        <thead><tr><th>التصنيف</th><th>الإجمالي</th><th>العدد</th></tr></thead>
        <tbody>
          {totals.map((total) => (
            <tr key={total.category}>
              <td>{EXPENSE_CATEGORIES[total.category]}</td>
              <td>{money(total.total)}</td>
              <td>{total.count}</td>
            </tr>
          ))}
          {totals.length === 0 && <tr><td colSpan={3} className="muted">لا مصروفات بعد.</td></tr>}
        </tbody>
      </table>

      <h3>المصروفات</h3>
      <table data-testid="expenses-table">
        <thead><tr><th>التاريخ</th><th>البيان</th><th>التصنيف</th><th>المشروع</th><th>المبلغ</th><th>الطريقة</th></tr></thead>
        <tbody>
          {expenses.map((expense) => (
            <tr key={expense.id}>
              <td>{expense.expenseDate}</td>
              <td>{expense.description}</td>
              <td>{EXPENSE_CATEGORIES[expense.category]}</td>
              <td>{expense.projectCode ?? 'إداري'}</td>
              <td>{money(expense.amount)}</td>
              <td>{expense.method === 0 ? 'نقدية' : 'بنك'}</td>
            </tr>
          ))}
          {expenses.length === 0 && <tr><td colSpan={6} className="muted">لا مصروفات بعد.</td></tr>}
        </tbody>
      </table>

      {canPost && (
        <form className="card inline" onSubmit={create} data-testid="expense-form">
          <h3>مصروف جديد</h3>
          <div className="row">
            <label>البيان<input data-testid="expense-description" value={form.description} onChange={(e) => setForm({ ...form, description: e.target.value })} required /></label>
            <label>المبلغ<input data-testid="expense-amount" value={form.amount} onChange={(e) => setForm({ ...form, amount: e.target.value })} required /></label>
          </div>
          <div className="row">
            <label>التصنيف
              <select data-testid="expense-category" value={form.category} onChange={(e) => setForm({ ...form, category: e.target.value })}>
                {EXPENSE_CATEGORIES.map((name, index) => <option key={index} value={String(index)}>{name}</option>)}
              </select>
            </label>
            <label>الطريقة
              <select data-testid="expense-method" value={form.method} onChange={(e) => setForm({ ...form, method: e.target.value })}>
                <option value="0">نقدية</option>
                <option value="1">بنك</option>
              </select>
            </label>
          </div>
          <label>المشروع (اتركه فارغًا للمصروف الإداري)
            <select data-testid="expense-project" value={form.projectId} onChange={(e) => setForm({ ...form, projectId: e.target.value })}>
              <option value="">إداري (بدون مشروع)</option>
              {projects.map((project) => <option key={project.id} value={project.id}>{project.code} — {project.name}</option>)}
            </select>
          </label>
          <button type="submit" data-testid="expense-create">تسجيل المصروف</button>
        </form>
      )}
    </section>
  );
}

function EquipmentScreen({ canManage, canPost }: { canManage: boolean; canPost: boolean }) {
  const [equipment, setEquipment] = useState<Equipment[]>([]);
  const [usage, setUsage] = useState<EquipmentUsage[]>([]);
  const [totals, setTotals] = useState<EquipmentTotal[]>([]);
  const [projects, setProjects] = useState<Project[]>([]);
  const [error, setError] = useState('');
  const [form, setForm] = useState({ code: '', name: '', isRented: '0', hourlyRate: '' });
  const [usageForm, setUsageForm] = useState({ equipmentId: '', projectId: '', usageDate: '2027-01-12', hours: '8' });

  const load = useCallback(async () => {
    try {
      const [nextEquipment, nextUsage, nextTotals, nextProjects] = await Promise.all([
        api.equipment(), api.equipmentUsage(), api.equipmentTotals(), api.projects(),
      ]);
      setEquipment(nextEquipment);
      setUsage(nextUsage);
      setTotals(nextTotals);
      setProjects(nextProjects);
      setUsageForm((current) => ({
        ...current,
        equipmentId: current.equipmentId || (nextEquipment[0]?.id ?? ''),
        projectId: current.projectId || (nextProjects[0]?.id ?? ''),
      }));
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  async function createEquipment(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.createEquipment({
        code: form.code, name: form.name,
        isRented: form.isRented === '1', hourlyRate: toMinor(form.hourlyRate || '0'),
      });
      setForm({ code: '', name: '', isRented: '0', hourlyRate: '' });
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function recordUsage(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.recordEquipmentUsage({
        equipmentId: usageForm.equipmentId, projectId: usageForm.projectId,
        usageDate: usageForm.usageDate, hours: Number(usageForm.hours), notes: null,
      });
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  return (
    <section>
      <h2>المعدات والآليات</h2>
      <p className="muted">تشغيل معدة على مشروع يُحمَّل على تكلفة المعدات: المملوكة تُقابَل بتشغيل داخلي، والمستأجرة بدائنون.</p>
      {error && <p className="error" data-testid="equipment-error">{error}</p>}

      <table data-testid="equipment-table">
        <thead><tr><th>الكود</th><th>المعدة</th><th>النوع</th><th>سعر الساعة</th></tr></thead>
        <tbody>
          {equipment.map((item) => (
            <tr key={item.id} data-testid={`equipment-${item.code}`}>
              <td>{item.code}</td>
              <td>{item.name}</td>
              <td>{item.isRented ? 'مستأجرة' : 'مملوكة'}</td>
              <td>{money(item.hourlyRate)}</td>
            </tr>
          ))}
          {equipment.length === 0 && <tr><td colSpan={4} className="muted">لا معدات بعد.</td></tr>}
        </tbody>
      </table>

      <h3>ساعات التشغيل</h3>
      <table data-testid="equipment-usage-table">
        <thead><tr><th>التاريخ</th><th>المعدة</th><th>المشروع</th><th>الساعات</th><th>القيمة</th></tr></thead>
        <tbody>
          {usage.map((row) => (
            <tr key={row.id}>
              <td>{row.usageDate}</td>
              <td>{row.equipmentName}</td>
              <td>{row.projectCode}</td>
              <td>{row.hours}</td>
              <td>{money(row.amount)}</td>
            </tr>
          ))}
          {usage.length === 0 && <tr><td colSpan={5} className="muted">لا تشغيل بعد.</td></tr>}
        </tbody>
      </table>

      <h3>الإجماليات لكل مشروع</h3>
      <table data-testid="equipment-totals-table">
        <thead><tr><th>المشروع</th><th>الساعات</th><th>الإجمالي</th></tr></thead>
        <tbody>
          {totals.map((row) => (
            <tr key={row.projectId}>
              <td>{row.projectCode}</td>
              <td>{row.hours}</td>
              <td>{money(row.total)}</td>
            </tr>
          ))}
          {totals.length === 0 && <tr><td colSpan={3} className="muted">لا إجماليات بعد.</td></tr>}
        </tbody>
      </table>

      {canManage && (
        <form className="card inline" onSubmit={createEquipment} data-testid="equipment-form">
          <h3>معدة جديدة</h3>
          <div className="row">
            <label>الكود<input data-testid="equipment-code" value={form.code} onChange={(e) => setForm({ ...form, code: e.target.value })} required /></label>
            <label>الاسم<input data-testid="equipment-name" value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} required /></label>
          </div>
          <div className="row">
            <label>النوع
              <select data-testid="equipment-rented" value={form.isRented} onChange={(e) => setForm({ ...form, isRented: e.target.value })}>
                <option value="0">مملوكة</option>
                <option value="1">مستأجرة</option>
              </select>
            </label>
            <label>سعر الساعة<input data-testid="equipment-rate" value={form.hourlyRate} onChange={(e) => setForm({ ...form, hourlyRate: e.target.value })} /></label>
          </div>
          <button type="submit" data-testid="equipment-create">إضافة المعدة</button>
        </form>
      )}

      {canPost && (
        <form className="card inline" onSubmit={recordUsage} data-testid="equipment-usage-form">
          <h3>تسجيل تشغيل</h3>
          <div className="row">
            <label>المعدة
              <select data-testid="usage-equipment" value={usageForm.equipmentId} onChange={(e) => setUsageForm({ ...usageForm, equipmentId: e.target.value })}>
                {equipment.map((item) => <option key={item.id} value={item.id}>{item.code} — {item.name}</option>)}
              </select>
            </label>
            <label>المشروع
              <select data-testid="usage-project" value={usageForm.projectId} onChange={(e) => setUsageForm({ ...usageForm, projectId: e.target.value })}>
                {projects.map((project) => <option key={project.id} value={project.id}>{project.code} — {project.name}</option>)}
              </select>
            </label>
          </div>
          <div className="row">
            <label>الساعات<input data-testid="usage-hours" value={usageForm.hours} onChange={(e) => setUsageForm({ ...usageForm, hours: e.target.value })} /></label>
            <label>التاريخ<input data-testid="usage-date" value={usageForm.usageDate} onChange={(e) => setUsageForm({ ...usageForm, usageDate: e.target.value })} /></label>
          </div>
          <button type="submit" data-testid="usage-create">تسجيل التشغيل</button>
        </form>
      )}
    </section>
  );
}

function PayrollScreen({ canManage, canPost }: { canManage: boolean; canPost: boolean }) {
  const [employees, setEmployees] = useState<Employee[]>([]);
  const [runs, setRuns] = useState<PayrollRun[]>([]);
  const [error, setError] = useState('');
  const [form, setForm] = useState({ code: '', name: '', job: 'عامل', monthlySalary: '' });
  const [runForm, setRunForm] = useState({ year: '2027', month: '1' });

  const load = useCallback(async () => {
    try {
      const [nextEmployees, nextRuns] = await Promise.all([api.employees(), api.payrollRuns()]);
      setEmployees(nextEmployees);
      setRuns(nextRuns);
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  async function createEmployee(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.createEmployee({
        code: form.code, name: form.name, job: form.job, monthlySalary: toMinor(form.monthlySalary),
      });
      setForm({ code: '', name: '', job: 'عامل', monthlySalary: '' });
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function createRun(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.createPayroll({
        year: Number(runForm.year),
        month: Number(runForm.month),
        notes: null,
        lines: employees.map((employee) => ({
          employeeId: employee.id, projectId: null, allowances: 0, deductions: 0,
        })),
      });
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function post(id: string) {
    try {
      await api.postPayroll(id);
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  return (
    <section>
      <h2>الرواتب والعمالة</h2>
      <p className="muted">مسير شهري واحد لكل شهر: إجمالي الأجور مدين على تكلفة العمالة، والصافي مستحق للعاملين، والاستقطاعات التزام منفصل.</p>
      {error && <p className="error" data-testid="payroll-error">{error}</p>}

      <table data-testid="employees-table">
        <thead><tr><th>الكود</th><th>الاسم</th><th>الوظيفة</th><th>الأجر الشهري</th></tr></thead>
        <tbody>
          {employees.map((employee) => (
            <tr key={employee.id} data-testid={`employee-${employee.code}`}>
              <td>{employee.code}</td>
              <td>{employee.name}</td>
              <td>{employee.job}</td>
              <td>{money(employee.monthlySalary)}</td>
            </tr>
          ))}
          {employees.length === 0 && <tr><td colSpan={4} className="muted">لا عمال بعد.</td></tr>}
        </tbody>
      </table>

      <h3>المسيرات</h3>
      <table data-testid="payroll-table">
        <thead><tr><th>الشهر</th><th>الإجمالي</th><th>الاستقطاعات</th><th>الصافي</th><th>الحالة</th><th /></tr></thead>
        <tbody>
          {runs.map((run) => (
            <tr key={run.id} data-testid={`payroll-${run.year}-${run.month}`}>
              <td>{run.year}/{run.month}</td>
              <td>{money(run.grossTotal)}</td>
              <td>{money(run.deductionsTotal)}</td>
              <td>{money(run.netTotal)}</td>
              <td>{PAYROLL_STATUS[run.status]}</td>
              <td className="actions">
                {canPost && run.status === 0 && <button onClick={() => post(run.id)}>ترحيل</button>}
              </td>
            </tr>
          ))}
          {runs.length === 0 && <tr><td colSpan={6} className="muted">لا مسيرات بعد.</td></tr>}
        </tbody>
      </table>

      {canManage && (
        <>
          <form className="card inline" onSubmit={createEmployee} data-testid="employee-form">
            <h3>عامل جديد</h3>
            <div className="row">
              <label>الكود<input data-testid="employee-code" value={form.code} onChange={(e) => setForm({ ...form, code: e.target.value })} required /></label>
              <label>الاسم<input data-testid="employee-name" value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} required /></label>
            </div>
            <div className="row">
              <label>الوظيفة<input data-testid="employee-job" value={form.job} onChange={(e) => setForm({ ...form, job: e.target.value })} /></label>
              <label>الأجر الشهري<input data-testid="employee-salary" value={form.monthlySalary} onChange={(e) => setForm({ ...form, monthlySalary: e.target.value })} required /></label>
            </div>
            <button type="submit" data-testid="employee-create">إضافة العامل</button>
          </form>

          <form className="card inline" onSubmit={createRun} data-testid="payroll-form">
            <h3>مسير شهري</h3>
            <div className="row">
              <label>السنة<input data-testid="payroll-year" value={runForm.year} onChange={(e) => setRunForm({ ...runForm, year: e.target.value })} /></label>
              <label>الشهر<input data-testid="payroll-month" value={runForm.month} onChange={(e) => setRunForm({ ...runForm, month: e.target.value })} /></label>
            </div>
            <p className="muted">يُنشأ المسير لكل العمال المسجّلين بأجرهم الأساسي.</p>
            <button type="submit" data-testid="payroll-create">إنشاء المسير</button>
          </form>
        </>
      )}
    </section>
  );
}

function ChequesScreen({ canPost }: { canPost: boolean }) {
  const [cheques, setCheques] = useState<Cheque[]>([]);
  const [totals, setTotals] = useState<ChequeTotal[]>([]);
  const [error, setError] = useState('');
  const [form, setForm] = useState({
    kind: '0', partyName: '', chequeNumber: '', bankName: '', dueDate: '2027-02-15', amount: '',
  });

  const load = useCallback(async () => {
    try {
      const [nextCheques, nextTotals] = await Promise.all([api.cheques(), api.chequeTotals()]);
      setCheques(nextCheques);
      setTotals(nextTotals);
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  async function register(event: React.FormEvent) {
    event.preventDefault();
    try {
      await api.registerCheque({
        kind: Number(form.kind), partyName: form.partyName, chequeNumber: form.chequeNumber,
        bankName: form.bankName, dueDate: form.dueDate, amount: toMinor(form.amount),
        projectId: null, notes: null,
      });
      setForm({ ...form, partyName: '', chequeNumber: '', amount: '' });
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function settle(action: 'collect' | 'bounce' | 'cancel', id: string) {
    try {
      if (action === 'collect') await api.collectCheque(id);
      else if (action === 'bounce') await api.bounceCheque(id);
      else await api.cancelCheque(id);
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  return (
    <section>
      <h2>الشيكات والبنوك</h2>
      <p className="muted">تسجيل الشيك قيد أول (برسم التحصيل أو شيكات صادرة)، والتحصيل أو الإرجاع قيد ثانٍ على البنك.</p>
      {error && <p className="error" data-testid="cheques-error">{error}</p>}

      <table data-testid="cheques-table">
        <thead><tr><th>النوع</th><th>الرقم</th><th>الجهة</th><th>البنك</th><th>الاستحقاق</th><th>المبلغ</th><th>الحالة</th><th /></tr></thead>
        <tbody>
          {cheques.map((cheque) => (
            <tr key={cheque.id} data-testid={`cheque-${cheque.chequeNumber}`}>
              <td>{CHEQUE_KINDS[cheque.kind]}</td>
              <td>{cheque.chequeNumber}</td>
              <td>{cheque.partyName}</td>
              <td>{cheque.bankName}</td>
              <td>{cheque.dueDate}</td>
              <td>{money(cheque.amount)}</td>
              <td>{CHEQUE_STATUS[cheque.status]}</td>
              <td className="actions">
                {canPost && cheque.status === 0 && (
                  <>
                    <button onClick={() => settle('collect', cheque.id)}>تحصيل/دفع</button>
                    <button onClick={() => settle('bounce', cheque.id)}>إرجاع</button>
                    <button onClick={() => settle('cancel', cheque.id)}>إلغاء</button>
                  </>
                )}
                <button onClick={() => window.open(`/print/cheque/${cheque.id}`, '_blank')}>طباعة</button>
              </td>
            </tr>
          ))}
          {cheques.length === 0 && <tr><td colSpan={8} className="muted">لا شيكات بعد.</td></tr>}
        </tbody>
      </table>

      <h3>الإجماليات</h3>
      <table data-testid="cheques-totals-table">
        <thead><tr><th>النوع</th><th>الحالة</th><th>الإجمالي</th><th>العدد</th></tr></thead>
        <tbody>
          {totals.map((total, index) => (
            <tr key={index}>
              <td>{CHEQUE_KINDS[total.kind]}</td>
              <td>{CHEQUE_STATUS[total.status]}</td>
              <td>{money(total.total)}</td>
              <td>{total.count}</td>
            </tr>
          ))}
          {totals.length === 0 && <tr><td colSpan={4} className="muted">لا إجماليات بعد.</td></tr>}
        </tbody>
      </table>

      {canPost && (
        <form className="card inline" onSubmit={register} data-testid="cheque-form">
          <h3>شيك جديد</h3>
          <div className="row">
            <label>النوع
              <select data-testid="cheque-kind" value={form.kind} onChange={(e) => setForm({ ...form, kind: e.target.value })}>
                <option value="0">شيك وارد</option>
                <option value="1">شيك صادر</option>
              </select>
            </label>
            <label>الجهة<input data-testid="cheque-party" value={form.partyName} onChange={(e) => setForm({ ...form, partyName: e.target.value })} required /></label>
          </div>
          <div className="row">
            <label>رقم الشيك<input data-testid="cheque-number" value={form.chequeNumber} onChange={(e) => setForm({ ...form, chequeNumber: e.target.value })} required /></label>
            <label>البنك<input data-testid="cheque-bank" value={form.bankName} onChange={(e) => setForm({ ...form, bankName: e.target.value })} required /></label>
          </div>
          <div className="row">
            <label>المبلغ<input data-testid="cheque-amount" value={form.amount} onChange={(e) => setForm({ ...form, amount: e.target.value })} required /></label>
            <label>تاريخ الاستحقاق<input data-testid="cheque-due" value={form.dueDate} onChange={(e) => setForm({ ...form, dueDate: e.target.value })} /></label>
          </div>
          <button type="submit" data-testid="cheque-create">تسجيل الشيك</button>
        </form>
      )}
    </section>
  );
}

function FinancialReportsScreen() {
  const [balance, setBalance] = useState<TrialBalanceRow[]>([]);
  const [cash, setCash] = useState<AccountBalanceRow[]>([]);
  const [ageing, setAgeing] = useState<AgeingRow[]>([]);
  const [projects, setProjects] = useState<Project[]>([]);
  const [projectId, setProjectId] = useState('');
  const [movement, setMovement] = useState<ProjectMovementRow[]>([]);
  const [ledger, setLedger] = useState<LedgerRow[]>([]);
  const [ledgerAccount, setLedgerAccount] = useState('');
  const [vatFrom, setVatFrom] = useState('2027-01-01');
  const [vatTo, setVatTo] = useState('2027-12-31');
  const [vat, setVat] = useState<VatReport | null>(null);
  const [error, setError] = useState('');

  const load = useCallback(async () => {
    try {
      const [nextBalance, nextCash, nextAgeing, nextProjects] = await Promise.all([
        api.trialBalance(), api.cashBank(), api.ageing(), api.projects(),
      ]);
      setBalance(nextBalance);
      setCash(nextCash);
      setAgeing(nextAgeing);
      setProjects(nextProjects);
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  async function showMovement(id: string) {
    setProjectId(id);
    if (!id) { setMovement([]); return; }
    try {
      setMovement(await api.projectMovement(id));
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function showVat() {
    try {
      setVat(await api.vat(vatFrom, vatTo));
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function showLedger(accountId: string) {
    setLedgerAccount(accountId);
    if (!accountId) { setLedger([]); return; }
    try {
      setLedger(await api.ledger(accountId));
    } catch (failure) {
      setError(describe(failure));
    }
  }

  return (
    <section>
      <h2>التقارير المالية</h2>
      {error && <p className="error" data-testid="financial-error">{error}</p>}

      <h3>إقرار الضريبة</h3>
      <div className="row">
        <label>من<input data-testid="vat-from" value={vatFrom} onChange={(e) => setVatFrom(e.target.value)} /></label>
        <label>إلى<input data-testid="vat-to" value={vatTo} onChange={(e) => setVatTo(e.target.value)} /></label>
        <button data-testid="vat-run" onClick={showVat}>احتساب</button>
      </div>
      {vat && (
        <div className="card">
          <table data-testid="vat-table">
            <thead><tr><th>الحساب</th><th>مدين</th><th>دائن</th><th>الصافي</th></tr></thead>
            <tbody>
              {vat.lines.map((line) => (
                <tr key={line.accountCode}>
                  <td>{line.accountCode} — {line.accountName}</td>
                  <td>{money(line.debit)}</td>
                  <td>{money(line.credit)}</td>
                  <td>{money(line.net)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          <p data-testid="vat-summary">
            ضريبة مبيعات مستحقة {money(vat.outputVat)} − ضريبة مشتريات {money(vat.inputVat)} = مستحق {money(vat.netDue)}
          </p>
        </div>
      )}

      <h3>ميزان المراجعة</h3>
      <table data-testid="trial-balance-table">
        <thead><tr><th>الحساب</th><th>مدين</th><th>دائن</th><th>الرصيد</th></tr></thead>
        <tbody>
          {balance.map((row) => (
            <tr key={row.accountId} data-testid={`balance-row-${row.code}`}>
              <td>{row.code} — {row.name}</td>
              <td>{money(row.debit)}</td>
              <td>{money(row.credit)}</td>
              <td>{money(row.balance)}</td>
            </tr>
          ))}
        </tbody>
      </table>

      <h3>النقدية والبنوك</h3>
      <table data-testid="cash-bank-table">
        <thead><tr><th>الحساب</th><th>الرصيد</th></tr></thead>
        <tbody>
          {cash.map((row) => (
            <tr key={row.accountId}>
              <td>{row.code} — {row.name}</td>
              <td>{money(row.balance)}</td>
            </tr>
          ))}
        </tbody>
      </table>

      <h3>حركة مشروع</h3>
      <div className="row">
        <label>المشروع
          <select data-testid="movement-project" value={projectId} onChange={(e) => void showMovement(e.target.value)}>
            <option value="">اختر مشروعًا</option>
            {projects.map((project) => <option key={project.id} value={project.id}>{project.code} — {project.name}</option>)}
          </select>
        </label>
        <label>دفتر أستاذ حساب
          <select data-testid="ledger-account" value={ledgerAccount} onChange={(e) => void showLedger(e.target.value)}>
            <option value="">اختر حسابًا</option>
            {balance.map((row) => <option key={row.accountId} value={row.accountId}>{row.code} — {row.name}</option>)}
          </select>
        </label>
      </div>

      {movement.length > 0 && (
        <table data-testid="movement-table">
          <thead><tr><th>الحساب</th><th>مدين</th><th>دائن</th><th>الرصيد</th></tr></thead>
          <tbody>
            {movement.map((row) => (
              <tr key={row.group}>
                <td>{row.group}</td>
                <td>{money(row.debit)}</td>
                <td>{money(row.credit)}</td>
                <td>{money(row.balance)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}

      {ledger.length > 0 && (
        <table data-testid="ledger-table">
          <thead><tr><th>التاريخ</th><th>المستند</th><th>مدين</th><th>دائن</th><th>الرصيد</th></tr></thead>
          <tbody>
            {ledger.map((row, index) => (
              <tr key={index}>
                <td>{row.entryDate}</td>
                <td>{row.docType} {row.docNumber}</td>
                <td>{money(row.debit)}</td>
                <td>{money(row.credit)}</td>
                <td>{money(row.runningBalance)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}

      <h3>أعمار الديون</h3>
      <table data-testid="ageing-table">
        <thead><tr><th>الجهة</th><th>النوع</th><th>حتى ٣٠</th><th>٣١–٦٠</th><th>٦١–٩٠</th><th>٩١–١٢٠</th><th>أكثر</th></tr></thead>
        <tbody>
          {ageing.map((row) => (
            <tr key={`${row.partyName}-${row.kind}`}>
              <td>{row.partyName}</td>
              <td>{row.kind}</td>
              <td>{money(row.current)}</td>
              <td>{money(row.days30)}</td>
              <td>{money(row.days60)}</td>
              <td>{money(row.days90)}</td>
              <td>{money(row.older)}</td>
            </tr>
          ))}
          {ageing.length === 0 && <tr><td colSpan={7} className="muted">لا مديونيات بعد.</td></tr>}
        </tbody>
      </table>
    </section>
  );
}

const MONTH_NAMES = ['يناير', 'فبراير', 'مارس', 'أبريل', 'مايو', 'يونيو', 'يوليو', 'أغسطس', 'سبتمبر', 'أكتوبر', 'نوفمبر', 'ديسمبر'];

function ClosingScreen({ canClose }: { canClose: boolean }) {
  const [year, setYear] = useState('2027');
  const [periods, setPeriods] = useState<FiscalPeriod[]>([]);
  const [opening, setOpening] = useState<OpeningBalance[]>([]);
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');

  const load = useCallback(async () => {
    try {
      const numericYear = Number(year);
      setPeriods(await api.closingPeriods(numericYear));
      setOpening(await api.openingBalances(numericYear));
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }, [year]);

  useEffect(() => { void load(); }, [load]);

  async function act(action: 'close' | 'reopen', month: number) {
    try {
      if (action === 'close') await api.closeMonth(Number(year), month);
      else await api.reopenMonth(Number(year), month);
      setMessage('');
      await load();
    } catch (failure) {
      setError(describe(failure));
    }
  }

  async function closeYear() {
    try {
      setPeriods(await api.closeYear(Number(year)));
      setMessage(`أُقفلت سنة ${year} وفُتحت شهور ${Number(year) + 1}.`);
      setError('');
    } catch (failure) {
      setError(describe(failure));
    }
  }

  return (
    <section>
      <h2>الإقفال</h2>
      <p className="muted">إقفال الشهر يمنع الترحيل فيه. إقفال السنة يُقفل شهورها ويفتح شهور السنة التالية. الأرصدة الافتتاحية تُقرأ من الدفتر بلا قيود جديدة.</p>
      {error && <p className="error" data-testid="closing-error">{error}</p>}
      {message && <p data-testid="closing-message">{message}</p>}

      <div className="row">
        <label>السنة<input data-testid="closing-year" value={year} onChange={(e) => setYear(e.target.value)} /></label>
        <label>&nbsp;
          {canClose && <button data-testid="closing-year-close" onClick={closeYear}>إقفال السنة {year}</button>}
        </label>
      </div>

      <table data-testid="periods-table">
        <thead><tr><th>الشهر</th><th>الحالة</th><th /></tr></thead>
        <tbody>
          {periods.map((period) => (
            <tr key={period.month} data-testid={`period-${period.year}-${period.month}`}>
              <td>{MONTH_NAMES[period.month - 1]}</td>
              <td>{period.isClosed ? 'مقفل' : 'مفتوح'}</td>
              <td className="actions">
                {canClose && !period.isClosed && <button onClick={() => act('close', period.month)}>إقفال</button>}
                {canClose && period.isClosed && <button onClick={() => act('reopen', period.month)}>إعادة فتح</button>}
              </td>
            </tr>
          ))}
          {periods.length === 0 && <tr><td colSpan={3} className="muted">لا فترات لهذه السنة.</td></tr>}
        </tbody>
      </table>

      <h3>الأرصدة الافتتاحية لسنة {year}</h3>
      <table data-testid="opening-table">
        <thead><tr><th>الحساب</th><th>الرصيد</th></tr></thead>
        <tbody>
          {opening.map((row) => (
            <tr key={row.accountId}>
              <td>{row.code} — {row.name}</td>
              <td>{money(row.balance)}</td>
            </tr>
          ))}
          {opening.length === 0 && <tr><td colSpan={2} className="muted">لا أرصدة سابقة.</td></tr>}
        </tbody>
      </table>
    </section>
  );
}

/// النسخ الاحتياطي: يعرض مجلد النسخ الفعلي على الجهاز، ويُنشئ نسخة، ويفحص، ويستعيد بنسخة أمان تلقائية.
function BackupScreen() {
  const [folder, setFolder] = useState('');
  const [files, setFiles] = useState<BackupFile[]>([]);
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  const load = useCallback(async () => {
    const result = await api.backups();
    setFolder(result.folder);
    setFiles(result.files);
  }, []);

  useEffect(() => { void load().catch((e: ApiError) => setError(e.message)); }, [load]);

  async function create() {
    setBusy(true); setError(''); setMessage('');
    try {
      const file = await api.createBackup();
      setMessage(`تم إنشاء نسخة: ${file.fileName} — ${file.fullPath}`);
      await load();
    } catch (e) { setError((e as ApiError).message); } finally { setBusy(false); }
  }

  async function verify(fileName: string) {
    setBusy(true); setError(''); setMessage('');
    try {
      const result = await api.verifyBackup(fileName);
      setMessage(result.message);
    } catch (e) { setError((e as ApiError).message); } finally { setBusy(false); }
  }

  async function restore(fileName: string) {
    if (!window.confirm(`استعادة من ${fileName}؟ سيتم استبدال بياناتك الحالية، وسيأخذ النظام نسخة أمان قبلها.`))
      return;
    setBusy(true); setError(''); setMessage('');
    try {
      const result = await api.restoreBackup(fileName);
      setMessage(result.message);
      await load();
    } catch (e) { setError((e as ApiError).message); } finally { setBusy(false); }
  }

  return (
    <section>
      <h2>النسخ الاحتياطي</h2>
      <p className="muted">مكان النسخ على هذا الجهاز: <code data-testid="backup-folder">{folder}</code></p>
      <button data-testid="backup-create" onClick={create} disabled={busy}>إنشاء نسخة الآن</button>
      {message && <p data-testid="backup-message">{message}</p>}
      {error && <p className="error" data-testid="backup-error">{error}</p>}
      <table>
        <thead>
          <tr><th>الملف</th><th>الحجم</th><th>التاريخ</th><th /></tr>
        </thead>
        <tbody>
          {files.map((file) => (
            <tr key={file.fileName} data-testid={`backup-row-${file.fileName}`}>
              <td>{file.fileName}</td>
              <td>{Math.round(file.sizeBytes / 1024)} ك.ب</td>
              <td>{file.createdAtUtc.slice(0, 16).replace('T', ' ')}</td>
              <td>
                <button onClick={() => verify(file.fileName)} disabled={busy}>فحص</button>
                <button onClick={() => restore(file.fileName)} disabled={busy}>استعادة</button>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      {files.length === 0 && <p className="muted" data-testid="backup-empty">لا توجد نسخ بعد.</p>}
    </section>
  );
}

/// دليل العملاء والمقاولين: كيان واحد بنوعين، الكود فريد داخل النوع، والإيقاف بدل الحذف.
function PartiesScreen({ canManage }: { canManage: boolean }) {
  const [kind, setKind] = useState(0);
  const [parties, setParties] = useState<Party[]>([]);
  const [code, setCode] = useState('');
  const [name, setName] = useState('');
  const [phone, setPhone] = useState('');
  const [taxNumber, setTaxNumber] = useState('');
  const [address, setAddress] = useState('');
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');
  const [statement, setStatement] = useState<PartyStatement | null>(null);
  const [importResult, setImportResult] = useState<ImportResult | null>(null);
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [opening, setOpening] = useState<{ party: Party; amount: string; date: string; accountId: string } | null>(null);
  const [openingPreview, setOpeningPreview] = useState<PartyOpeningPreview | null>(null);

  const load = useCallback(async () => {
    setParties(await api.parties(kind));
    setAccounts((await api.accounts()).filter((a) => a.isPostable));
  }, [kind]);

  useEffect(() => { void load().catch((e: ApiError) => setError(e.message)); }, [load]);

  async function create() {
    setError(''); setMessage('');
    try {
      const party = await api.createParty({
        kind, code, name, phone: phone || null, taxNumber: taxNumber || null, address: address || null,
      });
      setMessage(`تم إضافة ${PARTY_KINDS[party.kind]} ${party.code} — ${party.name}`);
      setCode(''); setName(''); setPhone(''); setTaxNumber(''); setAddress('');
      await load();
    } catch (e) { setError((e as ApiError).message); }
  }

  async function previewOpening() {
    if (!opening) return;
    setError(''); setMessage('');
    try {
      setOpeningPreview(await api.previewPartyOpening({
        partyId: opening.party.id, amount: toMinor(opening.amount), date: opening.date,
        counterAccountId: opening.accountId, notes: null,
      }));
    } catch (e) { setError((e as ApiError).message); setOpeningPreview(null); }
  }

  async function postOpening() {
    if (!opening) return;
    setError(''); setMessage('');
    try {
      const done = await api.postPartyOpening({
        partyId: opening.party.id, amount: toMinor(opening.amount), date: opening.date,
        counterAccountId: opening.accountId, notes: null,
      });
      setMessage(`تم ترحيل رصيد افتتاحي ${money(done.amount)} للطرف ${done.partyCode}`);
      setOpening(null); setOpeningPreview(null);
      await load();
    } catch (e) { setError((e as ApiError).message); }
  }

  async function importParties(file: File | null) {
    if (!file) return;
    setError(''); setMessage(''); setImportResult(null);
    try {
      const result = await api.importParties(file);
      setImportResult(result);
      setMessage(`تم استيراد ${result.created} طرفًا من ${result.rowsRead} صفًا`);
      await load();
    } catch (failure) {
      setError((failure as ApiError).message);
    }
  }

  async function showStatement(party: Party) {
    setError(''); setMessage('');
    try {
      setStatement(await api.partyStatement(party.id));
    } catch (e) { setError((e as ApiError).message); }
  }

  async function toggle(party: Party) {
    setError(''); setMessage('');
    try {
      await api.setPartyActive(party.id, !party.isActive);
      await load();
    } catch (e) { setError((e as ApiError).message); }
  }

  return (
    <section>
      <h2>العملاء والمقاولون</h2>
      <div className="row">
        {PARTY_KINDS.map((label, index) => (
          <button
            key={label}
            data-testid={`party-kind-${index}`}
            className={kind === index ? 'active' : ''}
            onClick={() => setKind(index)}
          >
            {label}
          </button>
        ))}
      </div>

      {canManage && (
        <div className="row">
          <label>الكود<input data-testid="party-code" value={code} onChange={(e) => setCode(e.target.value)} /></label>
          <label>الاسم<input data-testid="party-name" value={name} onChange={(e) => setName(e.target.value)} /></label>
          <label>الهاتف<input data-testid="party-phone" value={phone} onChange={(e) => setPhone(e.target.value)} /></label>
          <label>الرقم الضريبي<input data-testid="party-tax" value={taxNumber} onChange={(e) => setTaxNumber(e.target.value)} /></label>
          <label>العنوان<input data-testid="party-address" value={address} onChange={(e) => setAddress(e.target.value)} /></label>
          <button data-testid="party-create" onClick={create}>إضافة</button>
        </div>
      )}

      {canManage && (
        <div className="row">
          <a href={`/export/parties.csv?kind=${kind}`} data-testid="party-export" download>تصدير CSV (يفتح في Excel)</a>
          <label>استيراد CSV
            <input
              type="file"
              accept=".csv,text/csv"
              data-testid="party-import"
              onChange={(e) => { void importParties(e.target.files?.[0] ?? null); e.target.value = ''; }}
            />
          </label>
        </div>
      )}

      {importResult && importResult.errors.length > 0 && (
        <ul data-testid="party-import-errors">
          {importResult.errors.map((line) => <li key={line}>{line}</li>)}
        </ul>
      )}

      {message && <p data-testid="party-message">{message}</p>}
      {error && <p className="error" data-testid="party-error">{error}</p>}

      <table data-testid="party-table">
        <thead>
          <tr><th>الكود</th><th>الاسم</th><th>الهاتف</th><th>الرقم الضريبي</th><th>الحالة</th><th /></tr>
        </thead>
        <tbody>
          {parties.map((party) => (
            <tr key={party.id} data-testid={`party-row-${party.code}`}>
              <td>{party.code}</td>
              <td>{party.name}</td>
              <td>{party.phone ?? ''}</td>
              <td>{party.taxNumber ?? ''}</td>
              <td>{party.isActive ? 'نشط' : 'موقوف'}</td>
              <td>
                {canManage && (
                  <button
                    data-testid={`party-opening-${party.code}`}
                    onClick={() => {
                      setOpening({ party, amount: '', date: '2027-01-01', accountId: accounts[0]?.id ?? '' });
                      setOpeningPreview(null);
                    }}
                  >
                    رصيد افتتاحي
                  </button>
                )}
                <button data-testid={`party-statement-${party.code}`} onClick={() => showStatement(party)}>
                  كشف حساب
                </button>
                {canManage && (
                  <button data-testid={`party-toggle-${party.code}`} onClick={() => toggle(party)}>
                    {party.isActive ? 'إيقاف' : 'تنشيط'}
                  </button>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>

      {opening && (
        <div className="card">
          <h3>رصيد افتتاحي — {opening.party.code} {opening.party.name}</h3>
          <div className="row">
            <label>القيمة<input data-testid="opening-amount" value={opening.amount} onChange={(e) => setOpening({ ...opening, amount: e.target.value })} /></label>
            <label>التاريخ<input data-testid="opening-date" value={opening.date} onChange={(e) => setOpening({ ...opening, date: e.target.value })} /></label>
            <label>حساب الأرصدة الافتتاحية
              <select data-testid="opening-account" value={opening.accountId} onChange={(e) => setOpening({ ...opening, accountId: e.target.value })}>
                {accounts.map((a) => <option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}
              </select>
            </label>
            <button data-testid="opening-preview" onClick={previewOpening}>معاينة القيد</button>
          </div>

          {openingPreview && (
            <>
              <table data-testid="opening-preview-table">
                <thead><tr><th>الحساب</th><th>مدين</th><th>دائن</th></tr></thead>
                <tbody>
                  {openingPreview.lines.map((line) => (
                    <tr key={line.accountCode}>
                      <td>{line.accountCode} — {line.accountName}</td>
                      <td>{money(line.debit)}</td>
                      <td>{money(line.credit)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
              <p data-testid="opening-preview-summary">
                {openingPreview.summary} — إجمالي مدين {money(openingPreview.totalDebit)} = إجمالي دائن {money(openingPreview.totalCredit)}
              </p>
              <button data-testid="opening-post" onClick={postOpening}>ترحيل الرصيد الافتتاحي</button>
            </>
          )}
        </div>
      )}

      {statement && (
        <div className="card">
          <h3 data-testid="party-statement-title">كشف حساب {statement.code} — {statement.name}</h3>
          <p className="muted">{statement.note}</p>
          <table data-testid="party-accounts-table">
            <thead>
              <tr><th>الحساب</th><th>مدين</th><th>دائن</th><th>الرصيد</th></tr>
            </thead>
            <tbody>
              {statement.accounts.map((account) => (
                <tr key={account.code} data-testid={`party-account-${account.code}`}>
                  <td>{account.code} — {account.name}</td>
                  <td>{money(account.debit)}</td>
                  <td>{money(account.credit)}</td>
                  <td>{money(account.balance)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          <p data-testid="party-statement-net">
            صافي الموقف: {money(Math.abs(statement.netPosition))}{' '}
            {statement.netPosition >= 0 ? '(مستحق لنا على الطرف)' : '(مستحق للطرف علينا)'}
          </p>
          <h4>حركة الحساب الأساسي</h4>
          <table data-testid="party-statement-table">
            <thead>
              <tr><th>التاريخ</th><th>المستند</th><th>المرجع</th><th>مدين</th><th>دائن</th><th>الرصيد</th></tr>
            </thead>
            <tbody>
              {statement.lines.map((line, index) => (
                <tr key={`${line.document}-${index}`}>
                  <td>{line.date}</td>
                  <td>{line.document}</td>
                  <td>{line.reference}</td>
                  <td>{money(line.debit)}</td>
                  <td>{money(line.credit)}</td>
                  <td>{money(line.balance)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          <p data-testid="party-statement-balance">رصيد الحساب الأساسي: {money(statement.closingBalance)} (موجب = مدين، سالب = دائن)</p>
        </div>
      )}
    </section>
  );
}

/// دليل الحسابات: إضافة حساب، تعديل الاسم، وإيقاف الترحيل عليه. لا حذف.
function AccountsScreen({ canManage }: { canManage: boolean }) {
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [code, setCode] = useState('');
  const [name, setName] = useState('');
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');

  const load = useCallback(async () => {
    setAccounts(await api.accounts());
  }, []);

  useEffect(() => { void load().catch((e: ApiError) => setError(e.message)); }, [load]);

  async function create() {
    setError(''); setMessage('');
    try {
      const account = await api.createAccount({ code, name, isPostable: true });
      setMessage(`تم إضافة الحساب ${account.code} — ${account.name}`);
      setCode(''); setName('');
      await load();
    } catch (e) { setError((e as ApiError).message); }
  }

  async function save(account: Account, nextName: string, isPostable: boolean) {
    setError(''); setMessage('');
    try {
      await api.updateAccount(account.id, { code: account.code, name: nextName, isPostable });
      setMessage(`تم تحديث الحساب ${account.code}`);
      await load();
    } catch (e) { setError((e as ApiError).message); }
  }

  return (
    <section>
      <h2>دليل الحسابات</h2>
      {canManage && (
        <div className="row">
          <label>الكود<input data-testid="account-code" value={code} onChange={(e) => setCode(e.target.value)} /></label>
          <label>الاسم<input data-testid="account-name" value={name} onChange={(e) => setName(e.target.value)} /></label>
          <button data-testid="account-create" onClick={create}>إضافة حساب</button>
        </div>
      )}
      {message && <p data-testid="account-message">{message}</p>}
      {error && <p className="error" data-testid="account-error">{error}</p>}

      <table data-testid="account-table">
        <thead>
          <tr><th>الكود</th><th>الاسم</th><th>الترحيل</th><th /></tr>
        </thead>
        <tbody>
          {accounts.map((account) => (
            <tr key={account.id} data-testid={`account-row-${account.code}`}>
              <td>{account.code}</td>
              <td>{account.name}</td>
              <td>{account.isPostable ? 'يُرحَّل عليه' : 'موقوف'}</td>
              <td>
                {canManage && (
                  <>
                    <button
                      data-testid={`account-rename-${account.code}`}
                      onClick={() => {
                        const next = window.prompt('الاسم الجديد للحساب', account.name);
                        if (next) void save(account, next, account.isPostable);
                      }}
                    >
                      تعديل الاسم
                    </button>
                    <button
                      data-testid={`account-toggle-${account.code}`}
                      onClick={() => save(account, account.name, !account.isPostable)}
                    >
                      {account.isPostable ? 'إيقاف الترحيل' : 'تشغيل الترحيل'}
                    </button>
                  </>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  );
}
