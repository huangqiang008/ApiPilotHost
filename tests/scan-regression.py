import json
from http.cookiejar import CookieJar
from urllib.request import build_opener, HTTPCookieProcessor

import os
import socket
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
import urllib.parse
from pathlib import Path

client = build_opener(HTTPCookieProcessor(CookieJar()))

root = Path(__file__).resolve().parents[1]
source = sys.argv[1] if len(sys.argv) > 1 else None
with socket.socket() as sock:
    sock.bind(('127.0.0.1', 0))
    port = sock.getsockname()[1]
base = f'http://127.0.0.1:{port}/api/testpilot/'

def request(path, body=None, token=None, method=None):
    headers = {'Content-Type': 'application/json'}
    if token:
        headers['Authorization'] = 'Bearer ' + token
    req = urllib.request.Request(urllib.parse.urljoin(base, path), data=json.dumps(body).encode() if body is not None else None, headers=headers, method=method)
    with client.open(req, timeout=300) as response:
        payload = response.read()
        return json.loads(payload) if payload else None

with tempfile.TemporaryDirectory(prefix='testpilot-scan-test-') as data:
    env = dict(os.environ, TESTPILOT_ACCESS_PASSWORD='test-only-password', TESTPILOT_DATA_DIR=data)
    process = subprocess.Popen(['dotnet', os.environ.get('TESTPILOT_HOST_DLL', str(root / 'test-output/scan-build/TestPilot.Api.dll')), '--Port', str(port),
                                '--OpenApiPath', str(root / 'docs/api/openapi.json')], cwd=root, env=env,
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        for _ in range(100):
            try:
                request('/access/login', {'username': 'admin', 'password': 'test-only-password'})
                break
            except (OSError, urllib.error.URLError):
                time.sleep(.1)
        config = request('mcp/config', {'enabled': True, 'baseUrl': f'http://127.0.0.1:{port}'}, method='PUT')
        assert 'API_PILOT_MCP_TOKEN' not in config['configuration']['codex']
        bridge_config = json.loads(config['configuration']['claude'])['mcpServers']['testpilot']
        bridge_env = dict(os.environ, **bridge_config['env'])
        bridge_env.pop('API_PILOT_MCP_TOKEN', None)
        bridge = subprocess.run([bridge_config['command'], *bridge_config['args']], env=bridge_env,
                                input=json.dumps({'jsonrpc': '2.0', 'id': 1, 'method': 'tools/list'}) + '\n',
                                text=True, capture_output=True, timeout=20, check=True)
        oversized = ' ' * 2_000_001 + json.dumps({'jsonrpc': '2.0', 'id': 99, 'method': 'ping'})
        ping = json.dumps({'jsonrpc': '2.0', 'id': 100, 'method': 'ping'})
        recovery = subprocess.run([bridge_config['command'], *bridge_config['args']], env=bridge_env,
                                  input=oversized + '\n' + ping + '\n', text=True, capture_output=True, timeout=20, check=True)
        replies = [json.loads(line) for line in recovery.stdout.splitlines()]
        assert len(replies) == 2 and 'error' in replies[0] and replies[1]['id'] == 100, replies
        complete_tool = next(t for t in json.loads(bridge.stdout)['result']['tools'] if t['name'] == 'testpilot_complete_descriptions')
        assert complete_tool['inputSchema']['required'] == ['action', 'project_id'], complete_tool
        tools = json.loads(bridge.stdout)['result']['tools']
        assert len(tools) == 9
        assert set(next(t for t in tools if t['name'] == 'testpilot_execute_plan')['inputSchema']['required']) == {'plan_id', 'revision', 'project_id'}
        def call_tool(name, arguments):
            if name != 'testpilot_scan_apis':
                arguments = {'project_id': project_id, **arguments}
            return request('mcp', {'jsonrpc': '2.0', 'id': 4, 'method': 'tools/call',
                                   'params': {'name': name, 'arguments': arguments}})['result']
        def scan(arguments, preview_only=False):
            preview = call_tool('testpilot_scan_apis', {'action': 'preview', **arguments})
            if preview.get('isError') or preview_only:
                return preview
            assert not preview['structuredContent']['failures'], preview
            return call_tool('testpilot_scan_apis', {'action': 'apply', 'preview_id': preview['structuredContent']['previewId']})
        def retired(path, method):
            try:
                request(path, method=method)
                raise AssertionError('retired route still enabled: ' + path)
            except urllib.error.HTTPError as error:
                assert error.code == 410, (path, error.code)
        for method, routes in {
            'POST': 'apis/scan apis/import apis/try ai/generate-plan plans/id/execute backups/preview backups/id/apply scans/preview scans/id/apply plans/id/review suites/id/validate suites/id/execute plans/id/data-context plans/id/generate-data',
            'PUT': 'plans/id ai/config suites/id plans/id/data-rows',
            'DELETE': 'projects/id/apis plans/id suites/id',
            'GET': 'ai/config projects/id/backup runs/id/compare',
            'PATCH': 'apis/notes'
        }.items():
            for route in routes.split():
                retired(route, method)
        missing = scan({})
        assert missing.get('isError'), missing
        fixtures = None
        if source is None:
            fixtures = tempfile.TemporaryDirectory(prefix='testpilot-multi-')
            source = fixtures.name
            models = Path(source) / 'Shared'
            models.mkdir()
            (models / 'Shared.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>')
            (models / 'Dto.cs').write_text('''public class Dto {
/// <summary>记录编号</summary>
public int Id { get; set; }
public string Name { get; set; } public Dto Child { get; set; }
}''', encoding='utf-8')
            for name in ('First', 'Second'):
                folder = Path(source) / name
                folder.mkdir()
                (folder / f'{name}.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include="../Shared/Shared.csproj" /></ItemGroup></Project>')
                (folder / 'Program.cs').write_text('public class Program { public static void Main() {} }')
                (folder / f'{name}Controller.cs').write_text(f'''using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
[ApiController] [Route("{name}")] public class {name}Controller : ControllerBase {{
    [HttpGet] public string Get() => "ok";
    [HttpGet("anonymous")] public Task<Result> Anonymous() => new Service().Load();
    [HttpGet("list")] public Result List() => new Result(new List<Dto> {{ new Dto {{ Name = "sample" }} }}, 200);
    [HttpGet("branch")] public Result Branch(bool flag) {{
        if (flag) return new Result(new {{ count = 1 }}, 200);
        return new Result(new {{ text = "other" }}, 200);
    }}
    [HttpGet("assigned")] public Result Assigned() {{ var result = new Result(); result.Data = new {{ ready = true }}; return result; }}
    [HttpGet("typed")] public TypedResult Typed() => new TypedResult();
    [HttpGet("unknown")] public Result Unknown() => new Result((object)Activator.CreateInstance(typeof(Dto)), 200);
}}
public class Service {{
    public Task<Result> Load() => Task.FromResult(LoadCore());
    private Result LoadCore() {{
        Func<Result> unrelated = () => new Result(new {{ mustNotAppear = true }}, 200);
        if (DateTime.Now.Ticks == 0) return new Result();
        return new Result(new {{ ItemCode = "code", detail = new {{ ok = true }}, rows = new List<Dto>() }}, 200);
    }}
}}
public class Result {{
    public Result() {{}}
    public Result(object payload, int status) {{ Data = payload; Status = status; }}
    public int Status {{ get; set; }} public object Data {{ get; set; }}
}}
public class TypedResult {{ public int Status {{ get; set; }} public Dto Data {{ get; set; }} }}
''')
                subprocess.run(['dotnet', 'restore', str(folder / f'{name}.csproj'), '-v:q'], check=True, stdout=subprocess.DEVNULL)
        result = scan({'source_path': source})
        assert not result.get('isError'), result
        assert all(project['success'] for project in result['structuredContent']['projects']), result
        print(json.dumps(result['structuredContent'], ensure_ascii=False, indent=2))
        project_id = result['structuredContent']['projects'][-1]['projectId']
        assert request('workspace')['projectId'] == 'local'
        workspace = request('workspace?projectId=' + project_id)
        print('API count:', len(workspace['apis']))
        api_id = workspace['apis'][0]['id']
        context_result = call_tool('testpilot_complete_descriptions', {'action': 'context', 'api_id': api_id})
        assert not context_result.get('isError'), context_result
        context = context_result['structuredContent']
        target = context['input']['targets'][0]
        evidence = context['input']['sources'][0]['text'][:20]
        save_args = {'project_id': context['projectId'], 'api_id': api_id, 'revision': context['revision'],
                     'items': [{'id': target['id'], 'description': '测试说明', 'evidence': evidence}]}
        saved = call_tool('testpilot_complete_descriptions', {'action': 'save', **save_args})
        assert not saved.get('isError') and saved['structuredContent']['added'] == 1, saved
        assert call_tool('testpilot_complete_descriptions', {'action': 'save', **save_args}).get('isError')
        completion = request('mcp', {'jsonrpc': '2.0', 'id': 2, 'method': 'tools/call',
                                    'params': {'name': 'testpilot_complete_descriptions', 'arguments': {'action': 'context', 'project_id': project_id}}})['result']
        assert not completion.get('isError'), completion
        task = completion['structuredContent']
        assert task['mode'] == 'client_ai' and task['total'] == len(workspace['apis']) and not task['completed'], task
        direct = call_tool('testpilot_complete_descriptions', {'action': 'context', 'api_id': api_id})
        assert not direct.get('isError') and 'input' in direct['structuredContent'], direct
        context_again = call_tool('testpilot_complete_descriptions', {'action': 'context', 'api_id': api_id, 'project_id': task['projectId']})
        assert not context_again.get('isError'), context_again
        generation = call_tool('testpilot_get_plan_context', {'environment_id': 'local', 'test_cases': 'TC-001: HTTP 200'})
        assert not generation.get('isError'), generation
        prepared = generation['structuredContent']
        assert prepared['mode'] == 'client_ai' and not prepared['completed']
        assert prepared['context']['basis'] == 'testCases' and prepared['context']['testCases'][0]['text'] == 'TC-001: HTTP 200'
        get_api = next(api for api in workspace['apis'] if api['path'] == '/Second' and api['method'].upper() == 'GET') if fixtures else workspace['apis'][0]
        plan = {'name': 'MCP 测试计划', 'category': '源码扫描回归', 'environmentId': 'local',
                'steps': [{'id': 'step_1', 'apiId': get_api['id'], 'name': '查询', 'scenario': 'S01 查询', 'input': {},
                           'assertions': [{'kind': 'httpStatus', 'operator': 'equals', 'expected': 200}]}],
                'coverage': [{'apiId': get_api['id'], 'category': '源码扫描回归', 'scenario': 'S01 查询', 'evidence': 'TC-001: HTTP 200'}]}
        save_plan = {'project_id': prepared['projectId'], 'revision': prepared['revision'], 'plans': [plan]}
        assert call_tool('testpilot_save_plans', {**save_plan, 'revision': 'invalid'}).get('isError')
        if fixtures:
            other_project = next(p['projectId'] for p in result['structuredContent']['projects'] if p['projectId'] != prepared['projectId'])
            assert not call_tool('testpilot_get_plan_context', {'project_id': other_project}).get('isError')
        created = call_tool('testpilot_save_plans', save_plan)
        assert not created.get('isError'), created
        if fixtures:
            assert not any(p['id'] == created['structuredContent']['plans'][0]['id'] for p in request('workspace?projectId=' + other_project)['plans'])
            assert request('workspace')['projectId'] == 'local'
        assert any(p['id'] == created['structuredContent']['plans'][0]['id'] for p in request('workspace?projectId=' + project_id)['plans'])
        source_plan = call_tool('testpilot_get_plan_context', {'include_source': True, 'environment_id': 'local', 'api_ids': [get_api['id']]})
        assert not source_plan.get('isError') and source_plan['structuredContent']['context']['basis'] == 'sourceCode', source_plan
        if fixtures:
            assert len(result['structuredContent']['projects']) == 2
            assert len({p['projectId'] for p in result['structuredContent']['projects']}) == 2
            assert all(api['path'].startswith('/Second') for api in workspace['apis'])
            def resolve(schema):
                while '$ref' in schema:
                    schema = workspace['schemas'][schema['$ref'].split('/')[-1]]
                return schema
            def data_schema(route):
                operation = next(api for api in workspace['apis'] if api['path'] == '/Second/' + route)
                for media in operation['responses']['200']['content'].values():
                    envelope = resolve(media['schema'])
                    assert 'status' in envelope['properties']
                return resolve(envelope['properties']['data'])
            anonymous = data_schema('anonymous')
            assert set(anonymous['properties']) == {'itemCode', 'detail', 'rows'}, anonymous
            assert anonymous['properties']['itemCode']['type'] == 'string'
            assert 'code' in anonymous['properties']['itemCode']['description'], anonymous
            assert anonymous['properties']['detail']['properties']['ok']['type'] == 'boolean'
            assert 'true' in anonymous['properties']['detail']['properties']['ok']['description'], anonymous
            assert resolve(anonymous['properties']['rows']['items'])['properties']['id']['type'] == 'integer'
            assert resolve(anonymous['properties']['rows']['items'])['properties']['id']['description'] == '记录编号'
            assert 'sample' in resolve(anonymous['properties']['rows']['items'])['properties']['name']['description']
            assert not resolve(anonymous['properties']['rows']['items'])['properties']['child'].get('description')
            assert '$ref' in resolve(anonymous['properties']['rows']['items'])['properties']['child']
            assert anonymous.get('x-apiverify-source'), anonymous
            listed = data_schema('list')
            assert listed['type'] == 'array' and 'name' in resolve(listed['items'])['properties'], listed
            variants = data_schema('branch')['anyOf']
            assert {next(iter(v['properties'])) for v in variants} == {'count', 'text'}, variants
            assert data_schema('assigned')['properties']['ready']['type'] == 'boolean'
            assert 'id' in data_schema('typed')['properties']
            assert not data_schema('unknown').get('properties')
            assert workspace['schemas']['Result']['properties']['data'].get('properties') is None
            print('PASS: data inference across service calls, anonymous/nested objects, referenced DTO lists, alternatives, assignments, typed/unknown preservation and per-operation isolation.')
        else:
            assert any(api['path'] == '/ModelFormat/Health' for api in workspace['apis'])
            assert any(api['path'] == '/ModelFormat/FormatConvert/TaskQuery' for api in workspace['apis'])
        if fixtures:
            controller = Path(source) / 'Second' / 'SecondController.cs'
            controller.write_text(controller.read_text().replace('Name = "sample"', 'Name = "updated"'))
        second = scan({'source_path': source})['structuredContent']['projects']
        assert all(p['added'] == 0 and p['updated'] > 0 for p in second), second
        if fixtures:
            assert not any(p['changes']['affectedPlans'] for p in second), second
            assert not request('workspace?projectId=' + project_id)['plans'][0]['needsReview']
            assert any(a['id'] == api_id and '测试说明' in json.dumps(a, ensure_ascii=False) for a in request('workspace?projectId=' + project_id)['apis'])
        if fixtures:
            refreshed = request('workspace?projectId=' + project_id)['schemas']['Dto']['properties']['name']['description']
            assert 'updated' in refreshed and 'sample' not in refreshed, refreshed
            assert len({p['projectId'] for p in second}) == 2
            project_count = len(request('projects'))
            project_file = str(Path(source) / 'Second' / 'Second.csproj')
            preview = scan({'source_path': project_file}, preview_only=True)
            assert not preview.get('isError'), preview
            assert len(request('projects')) == project_count
            assert len(preview['structuredContent']['projects']) == 1
            preview_id = preview['structuredContent']['previewId']
            applied = call_tool('testpilot_scan_apis', {'action': 'apply', 'preview_id': preview_id})
            assert not applied.get('isError'), applied
            assert len(request('projects')) == project_count
            directory_scan = scan({'source_path': str(Path(source) / 'Second')})
            assert not directory_scan.get('isError'), directory_scan
            assert directory_scan['structuredContent']['projects'][0]['projectId'] == prepared['projectId']
            # Prepare removed routes without modifying saved interfaces; MCP apply removes only after confirmation.
            before_routes = {a['id'] for a in request('workspace?projectId=' + project_id)['apis']}
            controller.write_text(controller.read_text().replace('[HttpGet("unknown")]', '[HttpGet("renamed-unknown")]'))
            preview_data = scan({'source_path': project_file}, preview_only=True)['structuredContent']
            changes = preview_data['projects'][0]['changes']
            assert 'GET:/Second/unknown' in changes['removed'], changes
            assert 'GET:/Second/renamed-unknown' in changes['added'], changes
            assert {a['id'] for a in request('workspace?projectId=' + project_id)['apis']} == before_routes
            assert not call_tool('testpilot_scan_apis', {'action': 'apply', 'preview_id': preview_data['previewId']}).get('isError')
            assert not any(a['id'] == 'GET:/Second/unknown' for a in request('workspace?projectId=' + project_id)['apis'])
            print('PASS: MCP preview/apply, 25 retired HTTP routes, change confirmation and route removal, csproj/directory/root reuse without duplicate projects.')
            fixtures.cleanup()
        request('mcp/config', {'enabled': False}, method='PUT')
        try:
            scan({})
            raise AssertionError('disabled MCP should reject calls')
        except urllib.error.HTTPError as error:
            assert error.code == 401
        for api in workspace['apis']:
            print(api['method'], api['path'])
    finally:
        process.terminate()
        process.wait(timeout=10)
