import { expect, test } from '@playwright/test';

const admin = { user: 'admin', password: 'Web-Admin-2027!', name: 'مدير النظام' };
const viewer = { user: 'viewer1', password: 'Web-Viewer-2027!', name: 'مستخدم مطّلع' };

test('التجهيز ثم الدخول ثم الشاشات ثم الخروج ثم مستخدم محدود', async ({ page }) => {
  page.on('pageerror', (error) => console.log('[pageerror]', error.message));
  // 1) التجهيز الأول
  await page.goto('/');
  await expect(page.getByTestId('setup-form')).toBeVisible();
  await page.getByTestId('setup-company').fill('شركة المقاولات');
  await page.getByTestId('setup-country').fill('EG');
  await page.getByTestId('setup-currency').fill('EGP');
  await page.getByTestId('setup-username').fill(admin.user);
  await page.getByTestId('setup-display').fill(admin.name);
  await page.getByTestId('setup-password').fill(admin.password);
  await page.getByTestId('setup-confirm').fill(admin.password);
  await page.getByTestId('setup-submit').click();

  // 2) الدخول
  await expect(page.getByTestId('login-form')).toBeVisible();
  await page.getByTestId('login-username').fill(admin.user);
  await page.getByTestId('login-password').fill(admin.password);
  await page.getByTestId('login-submit').click();

  await expect(page.getByTestId('who')).toHaveText(admin.name);
  await expect(page.getByTestId('nav-projects')).toBeVisible();
  await expect(page.getByTestId('nav-users')).toBeVisible();
  await expect(page.getByTestId('nav-roles')).toBeVisible();
  await expect(page.getByTestId('nav-audit')).toBeVisible();

  // 2.9) دليل العملاء: عميل يُربط به المشروع
  await page.getByTestId('nav-parties').click();
  await page.getByTestId('party-code').fill('CL-1');
  await page.getByTestId('party-name').fill('شركة الإسكان');
  await page.getByTestId('party-phone').fill('01000000000');
  await page.getByTestId('party-create').click();
  await expect(page.getByTestId('party-row-CL-1')).toContainText('شركة الإسكان');
  await page.getByTestId('party-kind-1').click();
  await expect(page.getByTestId('party-row-CL-1')).toHaveCount(0);

  // 3) المشروعات: إنشاء مشروع مربوط بالعميل من الدليل
  await page.getByTestId('nav-projects').click();
  await page.getByTestId('project-code').fill('PRJ-001');
  await page.getByTestId('project-name').fill('برج المعادي');
  await page.getByTestId('project-value').fill('12000000');
  await page.getByTestId('project-customer').selectOption({ label: 'CL-1 — شركة الإسكان' });
  await page.getByTestId('project-create').click();
  await expect(page.getByTestId('project-PRJ-001')).toBeVisible();
  await expect(page.getByTestId('project-PRJ-001')).toContainText('مخطط');

  // 3.5) مستخلص العميل: إنشاء ثم اعتماد ثم ترحيل
  await page.getByTestId('nav-certificates').click();
  await page.getByTestId('certificate-project').selectOption({ label: 'PRJ-001 — برج المعادي' });
  await page.getByTestId('certificate-from').fill('2027-01-01');
  await page.getByTestId('certificate-to').fill('2027-01-31');
  await page.getByTestId('certificate-retention').fill('5');
  await page.getByTestId('certificate-advance').fill('10');
  await page.getByTestId('certificate-tax').fill('14');
  await page.getByTestId('line-description-0').fill('أعمال خرسانة');
  await page.getByTestId('line-quantity-0').fill('100');
  await page.getByTestId('line-price-0').fill('1000');
  await page.getByTestId('certificate-create').click();

  const row = page.getByTestId('certificate-2027-1');
  await expect(row).toBeVisible();
  await expect(row).toContainText('مسودة');

  await page.getByTestId('certificate-approve-2027-1').click();
  await expect(row).toContainText('معتمد');

  await page.getByTestId('certificate-post-2027-1').click();
  await expect(row).toContainText('مُرحَّل');

  // 3.5.1) طباعة المستخلص: صفحة عربية تحمل الشركة والمشروع والصافي
  const printTab = await Promise.all([
    page.waitForEvent('popup'),
    page.getByTestId('certificate-print-2027-1').click(),
  ]).then(([popup]) => popup);

  await printTab.waitForURL(/\/print\/certificate\//);
  await printTab.waitForLoadState('load');
  await expect(printTab.locator('body')).toContainText('مستخلص عميل');
  await expect(printTab.locator('body')).toContainText('شركة المقاولات');
  await expect(printTab.locator('body')).toContainText('100٬000٫00');
  await expect(printTab.locator('body')).toContainText('الضريبة (14٪)');
  await expect(printTab.locator('body')).toContainText('14٬000٫00');
  await printTab.close();

  // 3.6) مستخلص مقاول فرعي على نفس المشروع ونفس الفترة: لا يتعارض مع مستخلص العميل
  await page.getByTestId('certificate-kind').selectOption('1');
  await page.getByTestId('certificate-payee').fill('مقاول النجارة');
  await page.getByTestId('line-description-0').fill('أعمال نجارة');
  await page.getByTestId('line-quantity-0').fill('200');
  await page.getByTestId('line-price-0').fill('500');
  await page.getByTestId('certificate-create').click();

  const subcontractor = page.getByTestId('certificate-2027-2');
  await expect(subcontractor).toBeVisible();
  await expect(subcontractor).toContainText('مستخلص مقاول فرعي');
  await expect(subcontractor).toContainText('مقاول النجارة');

  await page.getByTestId('certificate-approve-2027-2').click();
  await page.getByTestId('certificate-post-2027-2').click();
  await expect(subcontractor).toContainText('مُرحَّل');

  // 3.7) دفعة مقدمة لمقاول ثم رصيدها
  await page.getByTestId('nav-movements').click();
  await page.getByTestId('movement-type').selectOption('1');
  // النوع المختار يُثبَت قبل الإدخال: لو أُرسل النموذج قبل تحديث الحالة لسُجّلت الحركة بنوع آخر.
  await expect(page.getByTestId('movement-type')).toHaveValue('1');
  await page.getByTestId('movement-party').fill('مقاول النجارة');
  await page.getByTestId('movement-amount').fill('100000');
  await expect(page.getByTestId('movement-party')).toHaveValue('مقاول النجارة');
  await page.getByTestId('movement-create').click();
  // الرسالة تحمل سبب الفشل كما تعرضه الشاشة، ومحتوى الجدول كما هو، فيُعرف السبب من التقرير.
  await expect(page.getByTestId('movements-table')).toContainText('دفعة مقدمة لمقاول', { timeout: 15_000 })
    .catch(async (failure: unknown) => {
      const shown = (await page.getByTestId('movements-error').textContent().catch(() => '')) ?? '';
      const table = ((await page.getByTestId('movements-table').textContent().catch(() => '')) ?? '')
        .replace(/\s+/g, ' ').slice(0, 300);
      throw new Error(`${(failure as Error).message}\nخطأ الشاشة: «${shown.trim()}»\nمحتوى الجدول: «${table}»`);
    });

  await expect(page.getByTestId('balances-table')).toContainText('مقاول النجارة');

  // 3.8) تقرير تكلفة المشروع: الإيراد المعتمد مقابل تكلفة المقاول
  await page.getByTestId('nav-report').click();
  const reportRow = page.getByTestId('report-PRJ-001');
  await expect(reportRow).toBeVisible();
  await expect(reportRow).toContainText('١٠٠٬٠٠٠');

  // 3.9) المشتريات: مورد ثم فاتورة ثم ترحيلها
  await page.getByTestId('nav-purchases').click();
  await page.getByTestId('supplier-code').fill('SUP-1');
  await page.getByTestId('supplier-name').fill('مورد الحديد');
  await page.getByTestId('supplier-create').click();
  await expect(page.getByTestId('purchase-supplier')).toContainText('مورد الحديد');

  await page.getByTestId('purchase-description').fill('حديد تسليح');
  await page.getByTestId('purchase-quantity').fill('5');
  await page.getByTestId('purchase-price').fill('20000');
  await page.getByTestId('purchase-create').click();

  const purchaseRow = page.getByTestId('purchase-2027-01-20-مورد الحديد');
  await expect(purchaseRow).toBeVisible();
  await expect(purchaseRow).toContainText('مسودة');
  await purchaseRow.getByRole('button', { name: 'ترحيل' }).click();
  await expect(purchaseRow).toContainText('مُرحَّلة');

  // 3.10) المخازن: صنف ثم توريد ثم صرف على المشروع
  await page.getByTestId('nav-stores').click();
  await page.getByTestId('item-code').fill('IT-1');
  await page.getByTestId('item-name').fill('أسمنت');
  await page.getByTestId('item-create').click();
  await expect(page.getByTestId('item-IT-1')).toBeVisible();

  // توريد ثم ترحيله، فيصبح الرصيد ١٠٠ بمتوسط ٥٠.
  await page.getByTestId('store-quantity').fill('100');
  await page.getByTestId('store-cost').fill('50');
  await page.getByTestId('store-create').click();
  await expect(page.getByTestId('store-documents-table')).toContainText('توريد');
  await page.getByTestId('store-documents-table').getByRole('button', { name: 'ترحيل' }).first().click();
  await expect(page.getByTestId('store-documents-table')).not.toContainText('مسودة');

  // صرف ٤٠ على المشروع ثم ترحيله، فيبقى ٦٠ في المخزن.
  await page.getByTestId('store-kind').selectOption('1');
  await page.getByTestId('store-quantity').fill('40');
  await page.getByTestId('store-create').click();
  await expect(page.getByTestId('store-documents-table')).toContainText('صرف على مشروع');
  await page.getByTestId('store-documents-table').getByRole('button', { name: 'ترحيل' }).first().click();
  await expect(page.getByTestId('store-documents-table')).not.toContainText('مسودة');
  await expect(page.getByTestId('item-IT-1')).toContainText('60');

  // 3.11) المدفوعات: سداد جزء من رصيد مورد الحديد
  await page.getByTestId('nav-payments').click();
  await page.getByTestId('payment-party').fill('مورد الحديد');
  await page.getByTestId('payment-amount').fill('5000');
  await page.getByTestId('payment-reference').fill('REF-1');
  // تخصيص جزء من الدفعة على فاتورة المشتريات المفتوحة
  await page.getByTestId('payment-open-documents').click();
  await expect(page.getByTestId('open-documents-table')).toContainText('فاتورة مشتريات');
  await page.getByTestId('allocation-فاتورة مشتريات').fill('2000');
  await page.getByTestId('payment-create').click();

  // بعد الحفظ: نفس اللوحة تُحدَّث تلقائيًا فتُظهر المخصَّص والمتبقي، بدل أن تختفي.
  await expect(page.getByTestId('open-documents-table')).toContainText('٢٬٠٠٠');
  await expect(page.getByTestId('open-documents-table')).toContainText('٩٨٬٠٠٠');

  await expect(page.getByTestId('payments-table')).toContainText('مورد الحديد');
  await expect(page.getByTestId('balance-مورد الحديد')).toContainText('٥٬٠٠٠');

  // 3.11.1) لوحة التخصيصات: تعديل المبلغ ثم فكّه، والمستندات المفتوحة تتحدّث في الحالتين
  await page.getByTestId('payments-table').getByRole('button', { name: 'تخصيصات' }).last().click();
  await expect(page.getByTestId('allocations-table')).toContainText('فاتورة مشتريات');
  await page.getByTestId('allocation-edit-فاتورة مشتريات').fill('1500');
  await page.getByTestId('allocation-edit-فاتورة مشتريات').blur();
  await expect(page.getByTestId('open-documents-table')).toContainText('١٬٥٠٠');

  await page.getByTestId('allocation-release-فاتورة مشتريات').click();
  await expect(page.getByTestId('allocations-empty')).toBeVisible();
  await expect(page.getByTestId('open-documents-table')).toContainText('١٠٠٬٠٠٠');

  // 3.12) مصروف نقدي إداري (نثريات) ومصروف على المشروع
  await page.getByTestId('nav-expenses').click();
  await page.getByTestId('expense-description').fill('كهرباء المكتب');
  await page.getByTestId('expense-amount').fill('300');
  await page.getByTestId('expense-category').selectOption('3');
  await page.getByTestId('expense-create').click();
  await expect(page.getByTestId('expenses-table')).toContainText('كهرباء المكتب');

  await page.getByTestId('expense-description').fill('وقود معدات');
  await page.getByTestId('expense-amount').fill('700');
  await page.getByTestId('expense-category').selectOption('2');
  await page.getByTestId('expense-project').selectOption({ label: 'PRJ-001 — برج المعادي' });
  await page.getByTestId('expense-create').click();
  // الإجماليات مجمَّعة بالتصنيف: إداري ٣٠٠ ومعدات ٧٠٠.
  await expect(page.getByTestId('expense-totals-table')).toContainText('إداري');
  await expect(page.getByTestId('expense-totals-table')).toContainText('٧٠٠');

  // 3.13) المعدات: معدة مستأجرة وتشغيل ٨ ساعات على المشروع
  await page.getByTestId('nav-equipment').click();
  await page.getByTestId('equipment-code').fill('EQ-2');
  await page.getByTestId('equipment-name').fill('ونش مستأجر');
  await page.getByTestId('equipment-rented').selectOption('1');
  await page.getByTestId('equipment-rate').fill('500');
  await page.getByTestId('equipment-create').click();
  await expect(page.getByTestId('equipment-EQ-2')).toBeVisible();

  await page.getByTestId('usage-hours').fill('8');
  await page.getByTestId('usage-create').click();
  await expect(page.getByTestId('equipment-usage-table')).toContainText('٤٬٠٠٠');
  await expect(page.getByTestId('equipment-totals-table')).toContainText('PRJ-001');

  // 3.14) الرواتب: عامل ومسير يناير ثم ترحيله
  await page.getByTestId('nav-payroll').click();
  await page.getByTestId('employee-code').fill('EMP-1');
  await page.getByTestId('employee-name').fill('عامل موقع');
  await page.getByTestId('employee-salary').fill('6000');
  await page.getByTestId('employee-create').click();
  await expect(page.getByTestId('employee-EMP-1')).toBeVisible();

  await page.getByTestId('payroll-year').fill('2027');
  await page.getByTestId('payroll-month').fill('1');
  await page.getByTestId('payroll-create').click();

  const payrollRow = page.getByTestId('payroll-2027-1');
  await expect(payrollRow).toBeVisible();
  await expect(payrollRow).toContainText('مسودة');
  await payrollRow.getByRole('button', { name: 'ترحيل' }).click();
  await expect(payrollRow).toContainText('مُرحَّل');

  // 3.15) الشيكات: شيك وارد ثم تحصيله
  await page.getByTestId('nav-cheques').click();
  await page.getByTestId('cheque-party').fill('شركة النيل');
  await page.getByTestId('cheque-number').fill('CHQ-1001');
  await page.getByTestId('cheque-bank').fill('البنك الأهلي');
  await page.getByTestId('cheque-amount').fill('20000');
  await page.getByTestId('cheque-create').click();

  const chequeRow = page.getByTestId('cheque-CHQ-1001');
  await expect(chequeRow).toBeVisible();
  await expect(chequeRow).toContainText('في المحفظة');
  await chequeRow.getByRole('button', { name: 'تحصيل/دفع' }).click();
  await expect(chequeRow).toContainText('محصَّل/مدفوع');

  // 3.16) التقارير المالية: ميزان المراجعة والأرصدة
  await page.getByTestId('nav-financial').click();
  await expect(page.getByTestId('trial-balance-table')).toContainText('مدينون');
  await expect(page.getByTestId('balance-row-4100')).toContainText('١٠٠٬٠٠٠');
  await expect(page.getByTestId('cash-bank-table')).toContainText('نقدية');

  // 3.17) الإقفال: إقفال يناير ثم إعادة فتحه
  await page.getByTestId('nav-closing').click();
  const january = page.getByTestId('period-2027-1');
  await expect(january).toContainText('مفتوح');
  await january.getByRole('button', { name: 'إقفال' }).click();
  await expect(january).toContainText('مقفل');
  await january.getByRole('button', { name: 'إعادة فتح' }).click();
  await expect(january).toContainText('مفتوح');

  // 4) المستخدمون: إنشاء مستخدم بدور مطّلع
  await page.getByTestId('nav-users').click();
  await page.getByTestId('user-username').fill(viewer.user);
  await page.getByTestId('user-display').fill(viewer.name);
  await page.getByTestId('user-password').fill(viewer.password);
  await page.getByTestId('user-role').selectOption({ label: 'مطّلع' });
  await page.getByTestId('user-create').click();
  await expect(page.getByTestId(`user-${viewer.user}`)).toBeVisible();

  // 5) الأدوار
  await page.getByTestId('nav-roles').click();
  await expect(page.getByTestId('role-مدير النظام')).toBeVisible();
  await expect(page.getByTestId('role-مطّلع')).toBeVisible();

  // 6) سجل التدقيق يحمل ما حدث
  await page.getByTestId('nav-audit').click();
  await expect(page.getByTestId('audit-table')).toContainText('Project');

  // 6.055) إقرار الضريبة: يحتسب من القيود المرحّلة
  await page.getByTestId('nav-financial').click();
  await page.getByTestId('vat-run').click();
  // مستخلص العميل (مبيعات ١٤٪) ومستخلص المقاول (مشتريات ١٤٪) في نفس الفترة ⇒ الصافي صفر.
  await expect(page.getByTestId('vat-summary')).toContainText('ضريبة مبيعات مستحقة ١٤٬٠٠٠');
  await expect(page.getByTestId('vat-summary')).toContainText('ضريبة مشتريات ١٤٬٠٠٠');
  await expect(page.getByTestId('vat-summary')).toContainText('مستحق ٠');

  // 6.06) كشف حساب العميل: يعرض مستخلص العميل المرحّل
  await page.getByTestId('nav-parties').click();
  await page.getByTestId('party-statement-CL-1').click();
  await expect(page.getByTestId('party-statement-table')).toContainText('مستخلص عميل');
  await expect(page.getByTestId('party-statement-balance')).toContainText('رصيد الحساب الأساسي');

  // كشف الطرف يعرض كل حساب على حدة (مدينون، محتجز، دفعات مقدمة) ثم صافي الموقف.
  await expect(page.getByTestId('party-account-1210')).toContainText('مدينون');
  // المستخلص: إجمالي ١٠٠٬٠٠٠، محتجز ٥٪ ودفعة مقدمة ١٠٪ وضريبة ١٤٪ ⇒ المدينون ٩٩٬٠٠٠.
  await expect(page.getByTestId('party-account-1210')).toContainText('٩٩٬٠٠٠');
  await expect(page.getByTestId('party-account-1230')).toContainText('٥٬٠٠٠');
  await expect(page.getByTestId('party-statement-net')).toContainText('صافي الموقف');

  // ورقة الطباعة تُحسب من نفس المصدر: نفس الحسابات وصافي الموقف.
  const printed = await page.request.get(`/print/statement?partyName=${encodeURIComponent('شركة الإسكان')}`);
  expect(printed.status()).toBe(200);
  const printedHtml = await printed.text();
  expect(printedHtml).toContain('صافي الموقف');
  expect(printedHtml).toContain('مدينون');
  expect(printedHtml).toContain('99٬000');

  // 6.07) دليل الحسابات: إضافة حساب جديد يظهر في الدليل
  await page.getByTestId('nav-accounts').click();
  await page.getByTestId('account-code').fill('3100');
  await page.getByTestId('account-name').fill('أرصدة افتتاحية');
  await page.getByTestId('account-create').click();
  await expect(page.getByTestId('account-row-3100')).toContainText('أرصدة افتتاحية');
  await page.getByTestId('account-toggle-3100').click();
  await expect(page.getByTestId('account-row-3100')).toContainText('موقوف');
  // إيقاف الترحيل يُخرجه من قوائم الحسابات القابلة للاستخدام، ثم يُعاد تشغيله ليُستخدم في الرصيد الافتتاحي.
  await page.getByTestId('account-toggle-3100').click();
  await expect(page.getByTestId('account-row-3100')).toContainText('يُرحَّل عليه');

  // 6.08) رصيد افتتاحي للعميل: معاينة قيد متوازن ثم ترحيله
  await page.getByTestId('nav-parties').click();
  await page.getByTestId('party-opening-CL-1').click();
  await page.getByTestId('opening-amount').fill('5000');
  await page.getByTestId('opening-account').selectOption({ label: '3100 — أرصدة افتتاحية' });
  await page.getByTestId('opening-preview').click();
  await expect(page.getByTestId('opening-preview-summary')).toContainText('إجمالي مدين');
  await page.getByTestId('opening-post').click();
  await expect(page.getByTestId('party-message')).toContainText('تم ترحيل رصيد افتتاحي');

  // 6.1) شاشة النسخ الاحتياطي: تُظهر مكان النسخ على الجهاز وتُنشئ نسخة فعلية
  await page.getByTestId('nav-backup').click();
  await expect(page.getByTestId('backup-folder')).toContainText('BUNYAN Backups');
  await page.getByTestId('backup-create').click();
  await expect(page.getByTestId('backup-message')).toContainText('تم إنشاء نسخة');

  // 6.14) استيراد الأطراف من CSV: ملف صفّه الثاني غير صالح يُرفض كله بلا كتابة
  await page.getByTestId('nav-parties').click();
  await page.getByTestId('party-import').setInputFiles({
    name: 'parties.csv',
    mimeType: 'text/csv',
    buffer: Buffer.from('kind,code,name\nCustomer,C-90,عميل مستورد\nCustomer,,بلا كود\n', 'utf8'),
  });
  await expect(page.getByTestId('party-error')).toContainText('سطر 3');
  await expect(page.getByTestId('party-row-C-90')).toHaveCount(0);

  // 6.15) مرفقات المستند: رفع ملف ثم حذفه
  await page.getByTestId('nav-certificates').click();
  await page.getByTestId('certificate-attachments-2027-1').click();
  await expect(page.getByTestId('attachments-folder')).toContainText('BUNYAN Attachments');
  await expect(page.getByTestId('attachments-empty')).toBeVisible();
  await page.getByTestId('attachment-input').setInputFiles({
    name: 'عقد.pdf', mimeType: 'application/pdf', buffer: Buffer.from('contract-bytes'),
  });
  await expect(page.getByTestId('attachments-table')).toContainText('عقد.pdf');
  await page.getByTestId('attachment-delete-عقد.pdf').click();
  await expect(page.getByTestId('attachments-empty')).toBeVisible();

  // 6.18) سياسة الاعتماد: الترحيل ممنوع قبل الاعتماد، ثم يُعتمد ويُرحَّل
  await page.getByTestId('nav-purchases').click();
  await page.getByTestId('policy-purchases-require').click();
  await page.getByTestId('purchase-description').fill('بند يحتاج اعتمادًا');
  await page.getByTestId('purchase-quantity').fill('1');
  await page.getByTestId('purchase-price').fill('300');
  await page.getByTestId('purchase-create').click();
  // صفّان بنفس التاريخ والمورد: الجديد هو الأخير
  const approvalRow = () => page.getByTestId('purchase-2027-01-20-مورد الحديد').last();
  await expect(approvalRow()).toContainText('مسودة');
  await page.getByTestId('purchase-post-2027-01-20-مورد الحديد').last().click();
  await expect(page.getByTestId('purchases-error')).toContainText('تحتاج اعتمادًا');

  await page.getByTestId('purchase-approve-2027-01-20-مورد الحديد').last().click();
  await expect(approvalRow()).toContainText('معتمدة');
  await page.getByTestId('purchase-post-2027-01-20-مورد الحديد').last().click();
  await expect(approvalRow()).toContainText('مُرحَّلة');

  // إرجاع السياسة إلى وضعها الافتراضي حتى لا تتأثر بقية الخطوات
  await page.getByTestId('policy-purchases-require').click();

  // 6.2) إلغاء مستخلص مرحّل من الشاشة: قيد عكسي + حالة «ملغى»
  await page.getByTestId('nav-certificates').click();
  const answers = ['خطأ في الكميات', '2027-02-10'];
  const answerDialogs = (dialog: import('@playwright/test').Dialog) => { void dialog.accept(answers.shift() ?? ''); };
  page.on('dialog', answerDialogs);
  await page.getByTestId('certificate-cancel-2027-1').click();
  page.off('dialog', answerDialogs);
  await expect(page.getByTestId('certificates-message')).toContainText('بقيد عكسي');
  await expect(page.getByTestId('certificate-2027-1')).toContainText('ملغى');

  // 7) الخروج يعيد شاشة الدخول
  await page.getByTestId('sign-out').click();
  await expect(page.getByTestId('login-form')).toBeVisible();

  // 8) الدخول بحساب محدود: لا شاشات إدارة
  await page.getByTestId('login-username').fill(viewer.user);
  await page.getByTestId('login-password').fill(viewer.password);
  await page.getByTestId('login-submit').click();

  // حساب جديد بكلمة مرور مؤقتة: الشاشة تطلب تغييرها، والواجهة البرمجية محجوبة قبل ذلك.
  await expect(page.getByTestId('change-password-form')).toBeVisible();
  const blockedBeforeChange = await page.request.get('/api/projects');
  expect(blockedBeforeChange.status()).toBe(403);

  await page.getByTestId('change-password-current').fill(viewer.password);
  await page.getByTestId('change-password-new').fill('Web-Viewer-2028!');
  await page.getByTestId('change-password-confirm').fill('Web-Viewer-2028!');
  await page.getByTestId('change-password-submit').click();

  await expect(page.getByTestId('who')).toHaveText(viewer.name);
  await expect(page.getByTestId('nav-projects')).toBeVisible();
  await expect(page.getByTestId('nav-users')).toHaveCount(0);
  await expect(page.getByTestId('nav-roles')).toHaveCount(0);
  await expect(page.getByTestId('nav-audit')).toHaveCount(0);

  // 9) والصلاحية مفروضة في الخادم لا في الواجهة فقط
  const forbidden = await page.request.get('/api/users');
  expect(forbidden.status()).toBe(403);
});
