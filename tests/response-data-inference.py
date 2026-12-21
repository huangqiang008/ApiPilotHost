"""Exercise the real exporter against compiled controllers without starting business services."""
import json
import subprocess
import tempfile
from pathlib import Path

root = Path(__file__).resolve().parents[1]
exporter = root / 'tools/TestPilot.Export/TestPilot.Export.csproj'

with tempfile.TemporaryDirectory(prefix='testpilot-response-') as temporary:
    folder = Path(temporary)
    project = folder / 'ResponseFixture.csproj'
    project.write_text('''<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup>
<TargetFrameworks>net10.0;net10.0-windows</TargetFrameworks><AssemblyName>Custom.Web.Fixture</AssemblyName><ImplicitUsings>enable</ImplicitUsings>
</PropertyGroup><ItemGroup><Compile Remove="Ignored.cs" /></ItemGroup></Project>''')
    (folder / 'Ignored.cs').write_text("public class Ignored { public void T(Dto d) { d.Name = \"excluded\"; } }")
    stale = folder / "bin/Debug/stale/ResponseFixture.dll"
    stale.parent.mkdir(parents=True)
    stale.write_bytes(b"stale")
    (folder / 'Program.cs').write_text('''using Microsoft.AspNetCore.Mvc;
public class Program { public static void Main() => throw new Exception("Must not run"); }
public class Dto {
    /// <summary>Unique record number</summary>
    public int Id { get; set; }
    public string Name { get; set; }
}
public class Result {
    public int Status { get; set; }
    public object Data { get; set; }
    public Result() {}
    public Result(object payload) { Data = payload; }
    public static Result Success(object obj) => new() { Status = 1, Data = obj };
    public static Result Wrap(object obj) => Success(obj);
    public static Result Named(int status, object obj) => new() { Status = status, Data = obj };
    public static Result Assigned(object obj) { var r = new Result(); r.Data = obj; return r; }
    public static Result Generic<T>(T obj) => new() { Data = obj };
    public static Result Constructed(object obj) => new(obj);
}
public class Service {
    public object Payload() => new { serviceValue = 3 };
    public object Identity(object value) => value;
    public Result Relay(object value) => Result.Wrap(value);
    public async Task<object> AsyncPayload(object value) { await Task.Yield(); return value; }
    public object Recursive(bool flag) => flag ? new { recursiveValue = 1 } : Recursive(flag);
}
[ApiController, Route("fixture")]
public class FixtureController : ControllerBase {
    [HttpGet("mapped")] public Result Mapped() => Result.Success(new { externalKey = new Dto().Id });
    [HttpGet("products")] public Result Products() {
        var product = new { name = "sample", code = "p1" };
        var dataGroups = new[] { product }.GroupBy(p => p.code)
            .Select(g => new { data_code = g.Key, params_data = new Dictionary<string, List<string>>() }).ToList();
        return Result.Success(new { product_name = product.name, product_code = product.code, data = dataGroups });
    }
    [HttpGet("direct")] public Result Direct() => Result.Success(new { total = 1, rows = new List<Dto>() });
    [HttpGet("other")] public Result Other() => Result.Success(new { url = "address" });
    [HttpGet("relay")] public Result Relay() => new Service().Relay(new { ready = true });
    [HttpGet("named")] public Result Named() => Result.Named(obj: new Dto(), status: 1);
    [HttpGet("assigned")] public Result Assigned() => Result.Assigned(new { assigned = true });
    [HttpGet("generic")] public Result Generic() => Result.Generic(new { genericValue = 1 });
    [HttpGet("constructor")] public Result Constructed() => Result.Constructed(new { constructorValue = 1 });
    [HttpGet("local")] public Result Local() { object value = new { localValue = 1 }; return Result.Success(value); }
    [HttpGet("reassigned")] public Result Reassigned() { object value; value = new { reassignedValue = 1 }; return Result.Success(value); }
    [HttpGet("cast")] public Result Cast() => Result.Success((object)new { castValue = 1 });
    [HttpGet("service")] public Result ServicePayload() => Result.Success(new Service().Payload());
    [HttpGet("identity")] public Result Identity() => Result.Success(new Service().Identity(new { identityValue = 1 }));
    [HttpGet("branch")] public Result Branch(bool flag) => Result.Success(flag ? (object)new { count = 1 } : new { text = "other" });
    [HttpGet("mvc"), ProducesResponseType(typeof(Result), 200)] public IActionResult Mvc() => Ok(Result.Wrap(new { mvcValue = 1 }));
    [HttpGet("unknown")] public Result Unknown() => Result.Success(Activator.CreateInstance(typeof(Dto)));
    [HttpGet("empty")] public Result NoData() => Result.Success(null);
    [HttpGet("plain")] public Result Plain() => new(new { plainValue = 1 });
    [HttpGet("async")] public async Task<Result> Async() => Result.Success(await new Service().AsyncPayload(new { asyncValue = 1 }));
    [HttpGet("recursive")] public Result Recursive(bool flag) => Result.Success(new Service().Recursive(flag));
}
''')
    subprocess.run(['dotnet', 'build', str(project), '-v:q'], check=True, timeout=90)
    output = folder / 'openapi.json'
    export_command = ['dotnet', 'run', '--project', str(exporter), '--', str(output), str(folder), str(project)]
    subprocess.run(export_command, check=True, cwd=root, timeout=90)
    document = json.loads(output.read_text(encoding='utf-8'))
    assert 'excluded' not in json.dumps(document)

    def resolve(schema):
        while '$ref' in schema:
            schema = document['components']['schemas'][schema['$ref'].split('/')[-1]]
        return schema

    def data(route):
        content = document['paths']['/fixture/' + route]['get']['responses']['200']['content']
        values = [resolve(media['schema'])['properties']['data'] for media in content.values()]
        assert all(value == values[0] for value in values), route
        return values[0]

    expected = {
        'direct': {'total', 'rows'}, 'other': {'url'}, 'relay': {'ready'},
        'named': {'id', 'name'}, 'assigned': {'assigned'}, 'generic': {'genericValue'},
        'constructor': {'constructorValue'}, 'local': {'localValue'},
        'reassigned': {'reassignedValue'}, 'cast': {'castValue'}, 'service': {'serviceValue'},
        'identity': {'identityValue'}, 'plain': {'plainValue'}, 'mvc': {'mvcValue'},
        'async': {'asyncValue'}, 'recursive': {'recursiveValue'},
    }
    for route, fields in expected.items():
        schema = data(route)
        assert set(resolve(schema).get('properties', {})) == fields, (route, schema)
        assert schema['nullable'] is True and schema['x-apiverify-source'], (route, schema)
    rows = data('direct')['properties']['rows']
    assert rows['type'] == 'array' and set(resolve(rows['items'])['properties']) == {'id', 'name'}
    assert {tuple(variant['properties']) for variant in data('branch')['anyOf']} == {('count',), ('text',)}
    assert '部分返回字段' in data('recursive')['description']
    assert data('mapped')['properties']['externalKey']['description'] == 'Unique record number'
    product = data('products')['properties']
    assert product['product_name']['description'] == '产品名称'
    assert product['product_code']['description'] == '产品编码'
    assert product['data']['description'] == '数据列表'
    assert product['data']['x-apiverify-description-source']
    fields = product['data']['items']['properties']
    assert fields['data_code']['description'] == '数据编码'
    assert fields['params_data']['additionalProperties']['items']['type'] == 'string'
    assert '[代码推断]' not in json.dumps(document, ensure_ascii=False)
    assert 'description' not in data('service')['properties']['serviceValue']
    for route in ('unknown', 'empty'):
        assert not data(route).get('properties') and not data(route).get('anyOf'), (route, data(route))
    assert not document['components']['schemas']['Result']['properties']['data'].get('properties')
    controller = folder / 'Program.cs'
    controller.write_text(controller.read_text().replace('total = 1, rows = new List<Dto>()', 'updatedTotal = 1, rows = new List<Dto>()'))
    subprocess.run(['dotnet', 'build', str(project), '--no-restore', '-v:q'], check=True, timeout=90)
    subprocess.run(export_command, check=True, cwd=root, timeout=90)
    document = json.loads(output.read_text(encoding='utf-8'))
    assert 'excluded' not in json.dumps(document)
    assert set(data('direct')['properties']) == {'updatedTotal', 'rows'}
    assert set(data('other')['properties']) == {'url'}
    print('PASS: exporter follows call arguments through object wrappers, helpers, locals, generics, constructors, async calls and branches; recursive paths are partial, schemas stay isolated and rescan refreshes fields.')
