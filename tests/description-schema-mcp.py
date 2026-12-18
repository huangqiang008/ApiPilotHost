"""Real MCP -> source exporter -> expanded data -> description save, in an isolated store."""
import json
from http.cookiejar import CookieJar
from urllib.request import build_opener, HTTPCookieProcessor

import difflib
import os
import socket
import subprocess
import tempfile
import time
import urllib.error
import urllib.request
import urllib.parse
from pathlib import Path

client = build_opener(HTTPCookieProcessor(CookieJar()))

root = Path(__file__).resolve().parents[1]
host_dll = Path(os.environ.get('TESTPILOT_HOST_DLL', root / 'test-output/description-fix/host/TestPilot.Api.dll'))

with tempfile.TemporaryDirectory(prefix='testpilot-description-mcp-') as temporary:
    folder = Path(temporary)
    source = folder / 'source'
    source.mkdir()
    project = source / 'Fixture.csproj'
    project.write_text('''<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup>
<TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>
</PropertyGroup></Project>''')
    code = source / 'Program.cs'
    code.write_text('''using Microsoft.AspNetCore.Mvc;
public class Program { public static void Main() => throw new Exception("Business services must not run"); }
public class Dto { public int Id { get; set; } public string Name { get; set; } }
public class Result {
    public int Status { get; set; } public object Data { get; set; }
    public static Result Success(object obj) => new() { Status = 1, Data = obj };
}
public class Service { public object Load() => new { total = 3, rows = new List<Dto>() }; }
[ApiController, Route("fixture")]
public class FixtureController : ControllerBase {
    [HttpGet("direct")] public Result Direct() => Result.Success(null); // direct payload
    [HttpGet("other")] public Result Other() => Result.Success(null); // other payload
}
''')
    subprocess.run(['dotnet', 'build', str(project), '-v:q'], check=True, timeout=90)
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = sock.getsockname()[1]
    base = f'http://127.0.0.1:{port}/api/testpilot/'

    def request(path, body=None, method=None):
        req = urllib.request.Request(urllib.parse.urljoin(base, path), data=json.dumps(body).encode() if body is not None else None,
                                     headers={'Content-Type': 'application/json'}, method=method)
        with client.open(req, timeout=180) as response:
            payload = response.read()
            return json.loads(payload) if payload else None

    def call(name, args, error=False):
        if name != 'testpilot_scan_apis':
            args = {'project_id': project_id, **args}
        result = request('mcp', {'jsonrpc': '2.0', 'id': 1, 'method': 'tools/call',
                                 'params': {'name': name, 'arguments': args}})['result']
        assert bool(result.get('isError')) == error, result
        return result if error else result['structuredContent']

    def data(route):
        api = call('testpilot_get_apis', {'api_id': 'GET:/fixture/' + route})
        schema = api['responses']['200']['content']['application/json']['schema']
        workspace = request('workspace?projectId=' + project_id)
        while '$ref' in schema:
            schema = workspace['schemas'][schema['$ref'].split('/')[-1]]
        return schema['properties']['data']

    with (folder / 'host.log').open('w', encoding='utf-8') as log:
        host = subprocess.Popen(['dotnet', str(host_dll), '--Port', str(port), '--OpenApiPath', str(root / 'docs/api/openapi.json')],
                                cwd=root, env=dict(os.environ, TESTPILOT_ACCESS_PASSWORD='test-only-password', TESTPILOT_DATA_DIR=str(folder / 'state')), stdout=log, stderr=log)
        try:
            for _ in range(100):
                try:
                    request('/access/login', {'username': 'admin', 'password': 'test-only-password'})
                    break
                except (OSError, urllib.error.URLError):
                    if host.poll() is not None:
                        raise RuntimeError((folder / 'host.log').read_text(encoding='utf-8'))
                    time.sleep(.1)
            request('mcp/config', {'enabled': True, 'baseUrl': f'http://127.0.0.1:{port}'}, method='PUT')
            preview = call('testpilot_scan_apis', {'action': 'preview', 'source_path': str(project)})
            assert not preview['failures'], preview
            project_id = call('testpilot_scan_apis', {'action': 'apply', 'preview_id': preview['previewId']})['projects'][0]['projectId']
            assert not data('direct').get('properties')
            code.write_text(code.read_text().replace('Result.Success(null); // direct payload',
                                                     'Result.Success(new Service().Load()); // direct payload').replace(
                                                     'Result.Success(null); // other payload', 'Result.Success(new { url = "address" }); // other payload'))
            context = call('testpilot_complete_descriptions', {'action': 'context', 'api_id': 'GET:/fixture/direct'})
            assert context['sourceSchema']['status'] == 'ready', context['sourceSchema']
            assert context['sourceSchema']['expandedApis'] == 2, context['sourceSchema']
            assert set(data('direct')['properties']) == {'total', 'rows'}
            assert set(data('other')['properties']) == {'url'}
            target = next(t for t in context['input']['targets'] if 'application/json' in t['name'] and t['name'].endswith('.total'))
            args = {'action': 'save', 'project_id': context['projectId'], 'api_id': context['apiId'],
                    'revision': context['revision'], 'items': [{'id': target['id'], 'description': '查询结果总数', 'evidence': 'total = 3'}]}
            saved = call('testpilot_complete_descriptions', args)
            assert saved['added'] == 1, saved
            before_repeat = request('workspace?projectId=' + project_id)
            again = call('testpilot_complete_descriptions', {'action': 'context'})
            after_repeat = request('workspace?projectId=' + project_id)
            difference = '\n'.join(difflib.unified_diff(
                json.dumps({'apis': before_repeat['apis'], 'schemas': before_repeat['schemas']}, indent=2, sort_keys=True).splitlines(),
                json.dumps({'apis': after_repeat['apis'], 'schemas': after_repeat['schemas']}, indent=2, sort_keys=True).splitlines()))
            assert again['sourceSchema']['updatedApis'] == 0, (again['sourceSchema'], difference)
            assert data('direct')['properties']['total']['description'] == '[AI 推断] 查询结果总数', data('direct')
            stale = call('testpilot_complete_descriptions', {'action': 'context', 'api_id': context['apiId']})
            code.write_text(code.read_text().replace('total = 3', 'newTotal = 3'))
            call('testpilot_complete_descriptions', dict(args, revision=stale['revision'], items=[]), error=True)
            refreshed = call('testpilot_complete_descriptions', {'action': 'context', 'api_id': context['apiId']})
            assert refreshed['sourceSchema']['status'] == 'ready', refreshed['sourceSchema']
            assert set(data('direct')['properties']) == {'newTotal', 'rows'}
            print('PASS: real MCP context rebuilds and expands formerly unknown data via service calls, saves new field descriptions, preserves them across contexts, rejects stale revisions and follows later source changes; target Main never runs.')
        finally:
            host.terminate()
            try:
                host.wait(timeout=10)
            except subprocess.TimeoutExpired:
                host.kill()
                host.wait(timeout=10)
