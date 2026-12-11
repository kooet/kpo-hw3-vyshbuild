import argparse
from concurrent.futures import ThreadPoolExecutor
import http.client
import json
from pathlib import Path
import subprocess
import time
import urllib.error
import urllib.request
import uuid

ROOT = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser()
parser.add_argument('--base-url', default='http://localhost:8080')
parser.add_argument('--with-failures', action='store_true')
args = parser.parse_args()
BASE = args.base_url.rstrip('/')


def call(path, method='GET', data=None, headers=None, expected=200, raw=False, timeout=60):
    request = urllib.request.Request(BASE + path, data=data, method=method, headers=headers or {})
    try:
        response = urllib.request.urlopen(request, timeout=timeout)
    except urllib.error.HTTPError as error:
        response = error
    with response:
        body = response.read()
        assert response.status in ((expected,) if isinstance(expected, int) else expected), (method, path, response.status, expected, body)
        return body if raw else json.loads(body)


def upload(assignment, filename, data, expected=201, student='Test Student', extra_fields=(), extra_file=False):
    boundary = uuid.uuid4().hex
    chunks = []
    for key, value in [('student', student), ('assignmentId', assignment), *extra_fields]:
        chunks.append(f'--{boundary}\r\nContent-Disposition: form-data; name="{key}"\r\n\r\n{value}\r\n'.encode())
    chunks.append(f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="{filename}"\r\nContent-Type: application/octet-stream\r\n\r\n'.encode())
    chunks.append(data)
    if extra_file:
        chunks.append(f'\r\n--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="second.cs"\r\n\r\nhello'.encode())
    chunks.append(f'\r\n--{boundary}--\r\n'.encode())
    return call('/submissions', 'POST', b''.join(chunks),
                {'Content-Type': f'multipart/form-data; boundary={boundary}'}, expected)


def compose(*commands):
    subprocess.run(['docker', 'compose', *commands], cwd=ROOT, check=True)


def summary(assignment, timeout=60):
    return call(f'/assignments/{assignment}/reports', timeout=timeout)


def wait_for_summary(assignment):
    deadline = time.monotonic() + 90
    while True:
        try:
            return summary(assignment, timeout=5)
        except (AssertionError, OSError, http.client.HTTPException, json.JSONDecodeError) as error:
            if time.monotonic() >= deadline:
                raise AssertionError('Services did not become ready') from error
            time.sleep(1)


assignment = 'TEST-' + uuid.uuid4().hex[:12]
assert wait_for_summary(assignment)['total'] == 0
call('/health')
assert b'upload-form' in call('/', raw=True)
source = (ROOT / 'examples' / 'project.zip').read_bytes()
valid = upload(assignment, 'project.zip', source)
submission_id = valid['submission']['id']
assert valid['report']['success'] is True
assert valid['report']['submissionId'] == submission_id
assert call(f'/submissions/{submission_id}') == valid['submission']
assert call(f'/submissions/{submission_id}/artifact', raw=True) == source
assert call(f'/submissions/{submission_id}/report') == valid['report']
assert call(f'/submissions/{submission_id}/analyze', 'POST') == valid['report']
failed = upload(assignment, 'readme-only.zip', (ROOT / 'examples' / 'readme-only.zip').read_bytes())
assert failed['report']['success'] is False
empty = upload(assignment, 'empty.cs', b'')
assert empty['report']['success'] is False
assert len({submission_id, failed['submission']['id'], empty['submission']['id']}) == 3
result = summary(assignment)
assert (result['total'], result['succeeded'], result['failed'], result['notAnalyzed']) == (3, 1, 2, 0)
assert len(result['submissions']) == 3
with ThreadPoolExecutor(max_workers=4) as pool:
    reports = list(pool.map(lambda _: call(f'/submissions/{submission_id}/analyze', 'POST'), range(8)))
assert all(report == valid['report'] for report in reports)
assert summary(assignment + '-OTHER')['total'] == 0
assert upload(assignment, 'Program.cs', b'Hello', expected=400, student='')['error'] == 'invalid_submission'
assert upload(assignment, 'large.cs', b'x' * (10 * 1024 * 1024 + 1), expected=413)['error'] == 'file_too_large'
assert upload(assignment, 'Program.cs', b'Hello', expected=400, extra_fields=[('student', 'Second')])['error'] == 'invalid_submission'
assert upload(assignment, 'Program.cs', b'Hello', expected=400, extra_file=True)['error'] == 'invalid_submission'
assert upload('invalid assignment', 'Program.cs', b'Hello', expected=400)['error'] == 'invalid_submission'
assert upload(assignment, '..', b'Hello', expected=400)['error'] == 'invalid_file'
call('/submissions', 'POST', b'{}', {'Content-Type': 'application/json'}, expected=400)
call('/submissions', 'POST', b'student=Test&assignmentId=HW-3', {'Content-Type': 'application/x-www-form-urlencoded'}, expected=400)
call('/submissions', 'POST', b'broken', {'Content-Type': 'multipart/form-data'}, expected=400)
call('/submissions/not-a-guid', expected=404)
call('/assignments/invalid%20assignment/reports', expected=400)
edge_assignment = assignment + '-EDGE'
large = upload(edge_assignment, 'limit.cs', b'x' * (10 * 1024 * 1024))
assert large['report']['success'] is True
unicode = upload(edge_assignment, 'Решение.cs', 'Console.WriteLine("Привет");'.encode(), student='Иванова Анна')
assert unicode['submission']['fileName'] == 'Решение.cs'
assert unicode['submission']['student'] == 'Иванова Анна'
assert unicode['report']['success'] is True
assert upload(edge_assignment, 'bad.zip', b'not a zip')['report']['success'] is False
assert summary(edge_assignment)['total'] == 3
assert summary(assignment)['total'] == 3
missing_id = str(uuid.uuid4())
call(f'/submissions/{missing_id}', expected=404)
call(f'/submissions/{missing_id}/artifact', expected=404)
call(f'/submissions/{missing_id}/report', expected=404)
call(f'/submissions/{missing_id}/analyze', 'POST', expected=404)
print('PASS: upload, report, failed build, empty file, repeat attempts, summary, artifact, validation, 404, UI')

if args.with_failures:
    try:
        compose('stop', 'analysis')
        pending = upload(assignment, 'project.zip', source, expected=(503, 504))
        pending_id = pending['submissionId']
        assert pending_id and pending['error'] == 'analysis_error'
        assert call(f'/submissions/{pending_id}/artifact', raw=True) == source
        call(f'/assignments/{assignment}/reports', expected=(503, 504))
    finally:
        compose('start', 'analysis')
    result = wait_for_summary(assignment)
    assert (result['total'], result['notAnalyzed']) == (4, 1)
    assert any(i['submission']['id'] == pending_id and i['success'] is None for i in result['submissions'])
    with ThreadPoolExecutor(max_workers=4) as pool:
        reports = list(pool.map(lambda _: call(f'/submissions/{pending_id}/analyze', 'POST'), range(8)))
    retried = reports[0]
    assert retried['success'] is True
    assert all(report == retried for report in reports), reports
    assert call(f'/submissions/{pending_id}/report') == retried
    assert call(f'/submissions/{pending_id}/analyze', 'POST') == retried
    assert summary(assignment)['notAnalyzed'] == 0
    try:
        compose('stop', 'store')
        error = upload(assignment, 'project.zip', source, expected=(503, 504))
        assert error['submissionId'] is None
        assert 'Store' in error['message']
        assert call(f'/submissions/{submission_id}/report')['success'] is True
    finally:
        compose('start', 'store')
    result = wait_for_summary(assignment)
    assert result['total'] == 4
    compose('restart', 'store', 'analysis', 'gateway')
    result = wait_for_summary(assignment)
    assert (result['total'], result['succeeded'], result['failed'], result['notAnalyzed']) == (4, 2, 2, 0)
    assert call(f'/submissions/{submission_id}/artifact', raw=True) == source
    print('PASS: Analysis unavailable, retry by ID, Store unavailable, persistence after restart')

print('All requested integration checks passed.')
