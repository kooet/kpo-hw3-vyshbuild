const $ = id => document.getElementById(id);
const labels = { Succeeded: 'Пройдена', Failed: 'Не пройдена', NotAnalyzed: 'Нет отчёта' };
const classes = { Succeeded: 'succeeded', Failed: 'failed', NotAnalyzed: 'pending' };

function element(tag, text, className) {
  const node = document.createElement(tag);
  if (text !== undefined) node.textContent = text;
  if (className) node.className = className;
  return node;
}

async function request(path, options) {
  const response = await fetch(path, options);
  const data = await response.json().catch(() => null);
  if (!response.ok) {
    const error = new Error(data?.message || `Ошибка HTTP ${response.status}`);
    error.submissionId = data?.submissionId;
    throw error;
  }
  return data;
}

function showError(target, error) {
  target.replaceChildren(element('p', error.message, 'error'));
  if (error.submissionId) {
    $('submission-id').value = error.submissionId;
    target.append(element('p', `ID сохранённой сдачи: ${error.submissionId}`, 'muted'));
  }
}

function statusBadge(status) {
  return element('span', labels[status] || status, `status ${classes[status] || 'pending'}`);
}

function reportCard(report) {
  const card = element('div', undefined, 'result');
  card.append(statusBadge(report.status), element('p', `ID: ${report.submissionId}`, 'muted'),
    element('p', `Проверено: ${new Date(report.checkedAt).toLocaleString('ru-RU')}`, 'muted'));
  const log = element('ul', undefined, 'log');
  for (const detail of report.details) log.append(element('li', detail));
  card.append(log);
  return card;
}

async function busy(form, target, action) {
  if (form.dataset.busy === 'true') return;
  form.dataset.busy = 'true';
  const buttons = [...form.querySelectorAll('button')];
  buttons.forEach(b => b.disabled = true);
  target.replaceChildren(element('p', 'Выполняется запрос…', 'muted'));
  try { await action(); }
  catch (error) { showError(target, error); }
  finally {
    delete form.dataset.busy;
    buttons.forEach(b => b.disabled = false);
  }
}

$('upload-form').addEventListener('submit', event => {
  event.preventDefault();
  const form = event.currentTarget;
  const target = $('upload-result');
  const body = new FormData(form);
  busy(form, target, async () => {
    const data = await request('/submissions', { method: 'POST', body });
    $('submission-id').value = data.submission.id;
    $('summary-assignment').value = data.submission.assignmentId;
    target.replaceChildren(reportCard(data.report));
  });
});

function getReport(retry) {
  const form = $('report-form');
  const target = $('report-result');
  const id = $('submission-id').value.trim();
  if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id)) {
    showError(target, new Error('Укажите корректный UUID сдачи.'));
    return;
  }
  busy(form, target, async () => {
    const report = await request(`/submissions/${id}/${retry ? 'analyze' : 'report'}`, { method: retry ? 'POST' : 'GET' });
    target.replaceChildren(reportCard(report));
  });
}

$('report-form').addEventListener('submit', event => { event.preventDefault(); getReport(false); });
$('retry').addEventListener('click', () => getReport(true));
$('summary-form').addEventListener('submit', event => {
  event.preventDefault();
  const form = event.currentTarget;
  const target = $('summary-result');
  const assignment = encodeURIComponent($('summary-assignment').value.trim());
  busy(form, target, async () => {
    const data = await request(`/assignments/${assignment}/reports`);
    const stats = element('div', undefined, 'stats');
    for (const [label, value] of [['Всего', data.total], ['Пройдена', data.succeeded], ['Не пройдена', data.failed], ['Нет отчёта', data.notAnalyzed]]) {
      const item = element('div', undefined, 'stat');
      item.append(element('strong', String(value)), element('span', label));
      stats.append(item);
    }
    target.replaceChildren(stats);
    if (!data.submissions.length) target.append(element('p', 'По этому заданию пока нет сдач.', 'muted'));
    for (const item of data.submissions) {
      const sub = item.submission;
      const row = element('article', undefined, 'attempt');
      const heading = element('div', undefined, 'attempt-heading');
      heading.append(element('strong', sub.student), statusBadge(item.status));
      row.append(heading, element('p', `${sub.fileName} · ${new Date(sub.submittedAt).toLocaleString('ru-RU')}`, 'muted'));
      const link = element('a', 'Скачать артефакт');
      link.href = `/submissions/${sub.id}/artifact`;
      row.append(link, element('p', `ID: ${sub.id}`, 'muted'));
      if (item.report) {
        const details = element('details');
        details.append(element('summary', 'Журнал проверки'));
        const log = element('ul', undefined, 'log');
        for (const message of item.report.details) log.append(element('li', message));
        details.append(log);
        row.append(details);
      } else {
        const retry = element('button', 'Повторить анализ', 'secondary');
        retry.addEventListener('click', () => {
          if ($('report-form').dataset.busy === 'true') return;
          $('submission-id').value = sub.id;
          getReport(true);
          $('report-form').scrollIntoView();
        });
        row.append(retry);
      }
      target.append(row);
    }
  });
});
