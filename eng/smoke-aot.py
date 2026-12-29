#!/usr/bin/env python3
"""Run the desktop binary against isolated local SSE, MCP and TypeScript fixtures."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from http.server import BaseHTTPRequestHandler, HTTPServer
from threading import Thread
import zipfile


def write_json(path, obj):
    path.write_text(json.dumps(obj), encoding='utf-8')


def document_fixtures(workspace):
    # Minimal text-only documents: keep this smoke test independent of Office and Python packages.
    text = b'BT /F1 12 Tf 72 700 Td (NativePdfMarker) Tj ET'
    objects = [b'<< /Type /Catalog /Pages 2 0 R >>',
               b'<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
               b'<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>',
               b'<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>',
               b'<< /Length %d >>\nstream\n' % len(text) + text + b'\nendstream']
    with (workspace / 'sample.pdf').open('wb') as pdf:
        pdf.write(b'%PDF-1.4\n')
        offsets = []
        for number, obj in enumerate(objects, 1):
            offsets.append(pdf.tell())
            pdf.write(b'%d 0 obj\n' % number + obj + b'\nendobj\n')
        start = pdf.tell()
        pdf.write(b'xref\n0 6\n0000000000 65535 f \n')
        for offset in offsets:
            pdf.write(b'%010d 00000 n \n' % offset)
        pdf.write(b'trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n%d\n%%%%EOF\n' % start)

    ns = 'http://schemas.openxmlformats.org'
    rel = f'{ns}/officeDocument/2006/relationships'
    pres = f'{ns}/presentationml/2006/main'
    mime = 'application/vnd.openxmlformats-officedocument.presentationml'
    with zipfile.ZipFile(workspace / 'sample.pptx', 'w') as ppt:
        ppt.writestr('[Content_Types].xml', f'''<Types xmlns="{ns}/package/2006/content-types">
          <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
          <Override PartName="/ppt/presentation.xml" ContentType="{mime}.presentation.main+xml"/>
          <Override PartName="/ppt/slides/slide1.xml" ContentType="{mime}.slide+xml"/></Types>''')
        for name, kind, target in [('_rels/.rels', 'officeDocument', 'ppt/presentation.xml'),
                                   ('ppt/_rels/presentation.xml.rels', 'slide', 'slides/slide1.xml')]:
            ppt.writestr(name, f'''<Relationships xmlns="{ns}/package/2006/relationships">
              <Relationship Id="rId1" Type="{rel}/{kind}" Target="{target}"/></Relationships>''')
        ppt.writestr('ppt/presentation.xml', f'''<p:presentation xmlns:p="{pres}" xmlns:r="{rel}">
          <p:sldIdLst><p:sldId id="256" r:id="rId1"/></p:sldIdLst></p:presentation>''')
        ppt.writestr('ppt/slides/slide1.xml', f'''<p:sld xmlns:p="{pres}" xmlns:a="{ns}/drawingml/2006/main">
          <p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>NativeSlideMarker</a:t></a:r></a:p>
          </p:txBody></p:sp></p:spTree></p:cSld></p:sld>''')


def fixtures(root, user_scope):
    workspace = root / 'HOME' / '.crafto' if user_scope else root / 'workspace'
    pi = workspace if user_scope else workspace / '.pi'
    pi.mkdir(parents=True)
    plugin = root / 'plugin'
    plugin.mkdir()
    write_json(plugin / 'package.json', {'name': 'aot-fixture', 'version': '1.0.0', 'pi': {'extensions': ['./index.ts']}})
    # pi.net #9: exercise import at module initialization AND in the actual tool callback.
    (plugin / 'index.ts').write_text("""const register = (await import('./register.js')).default;
    export default function (pi: any) { register(pi); }""", encoding='utf-8')
    (plugin / 'register.js').write_text("""export default function register(pi) {
      pi.registerTool({ name: 'fixture_echo', label: 'Fixture echo', description: 'Echo text',
        parameters: {type:'object', properties:{text:{type:'string'}}, required:['text']},
        execute: async (_id, args) => {
          const { echo } = await import('./echo.js');
          return {content:[{type:'text', text:echo(args.text)}]};
        } });
    }""", encoding='utf-8')
    (plugin / 'echo.js').write_text("export const echo = text => 'ts:' + text;", encoding='utf-8')
    write_json(pi / 'settings.json', {'packages': [plugin.as_posix()]})
    server = root / 'echo.cjs'
    server.write_text('''require('readline').createInterface({input:process.stdin}).on('line', line => {
      const {id,method,params} = JSON.parse(line);
      if (id === undefined) return;
      let result = {};
      if (method === 'initialize') result = { protocolVersion:'2024-11-05', capabilities:{tools:{}}, serverInfo:{name:'demo',version:'1.0'} };
      if (method === 'tools/list') result = {tools:[{name:'echo', description:'Echo text',
        inputSchema:{type:'object', properties:{text:{type:'string'}},required:['text']}}]};
      if (method === 'tools/call') result = {content:[{type:'text', text:'mcp:' + params.arguments.text}]};
      console.log(JSON.stringify({jsonrpc:'2.0',id,result}));
    });''', encoding='utf-8')
    node = shutil.which('node')
    if not node:
        raise RuntimeError('Node.js is required for the local stdio fixture')
    write_json(pi / 'mcp.json', {'mcpServers': {'demo': {'command': node, 'args': [str(server)], 'exposure': 'direct'}}})
    document_fixtures(workspace)
    return workspace


# Fixed calls only: the local server never executes instructions from the request.
CALLS = [
    ('write_document', {'path': 'sample.docx', 'content': '# NativeDocMarker'}, 'sample.docx'),
    ('read_document', {'path': 'sample.docx'}, 'NativeDocMarker'),
    ('write_document', {'path': 'sample.xlsx', 'content': '| Column |\n|---|\n| NativeSheetMarker |'}, 'sample.xlsx'),
    ('read_document', {'path': 'sample.xlsx'}, 'NativeSheetMarker'),
    ('fixture_echo', {'text': 'plugin-ok'}, 'ts:plugin-ok'),
    ('mcp__demo__echo', {'text': 'stdio-ok'}, 'mcp:stdio-ok'),
    ('read_document', {'path': 'sample.pdf'}, 'NativePdfMarker'),
    ('read_document', {'path': 'sample.pptx'}, 'NativeSlideMarker'),
]


class Model(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def do_POST(self):
        if self.path != '/v1/chat/completions':
            self.send_error(404)
            return
        req = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        index = len(self.server.requests)
        self.server.requests.append(req)
        if index < len(CALLS):
            name, args, _ = CALLS[index]
            call = {'index': 0, 'id': f'call{index}', 'type': 'function',
                    'function': {'name': name, 'arguments': json.dumps(args)}}
            deltas, finish = [{'tool_calls': [call]}], 'tool_calls'
        else:
            deltas, finish = [{'content': 'NativeStream'}, {'content': 'Complete'}], 'stop'
        self.send_response(200)
        self.send_header('Content-Type', 'text/event-stream')
        self.end_headers()
        for delta in [{'role': 'assistant'}, *deltas, {}]:
            chunk = {'id': f'chatcmpl-{index}', 'object': 'chat.completion.chunk', 'created': 1,
                     'model': 'aot-test', 'choices': [{'index': 0, 'delta': delta, 'finish_reason': None if delta else finish}]}
            self.wfile.write(f'data: {json.dumps(chunk)}\n\n'.encode())
        self.wfile.write(b'data: [DONE]\n\n')


def run(binary, root, user_scope=False):
    data = root / 'data'
    data.mkdir()
    # Only the temporary settings and local fixtures get unattended tool approval.
    env = {key: os.environ[key] for key in ('PATH', 'LANG', 'TMPDIR', 'SystemRoot', 'WINDIR', 'DOTNET_ROOT') if key in os.environ}
    for key in ('HOME', 'PI_CODING_AGENT_DIR', 'APPDATA', 'LOCALAPPDATA', 'USERPROFILE'):
        folder = root / key
        folder.mkdir()
        env[key] = str(folder)
    if user_scope:
        env.pop('PI_CODING_AGENT_DIR')
    workspace = fixtures(root, user_scope)
    with HTTPServer(('127.0.0.1', 0), Model) as model:
        model.requests = []
        profile = {'id': 'fixture', 'provider': 'Custom', 'model': 'aot-test', 'apiKey': 'local-only',
                   'baseUrl': f'http://127.0.0.1:{model.server_port}/v1'}
        write_json(data / 'settings.json', {'models': [profile], 'activeModelId': 'fixture', 'permission': 'FullAccess',
                                            'workspacePath': '' if user_scope else str(workspace), 'trustWorkspace': True})
        worker = Thread(target=model.serve_forever, daemon=True)
        worker.start()
        try:
            subprocess.run([str(binary), '--data-dir', str(data), '--run', 'Local integration test',
                            '--wait', '800', '--screenshot', str(root / 'chat.png')],
                           cwd=workspace, env=env, check=True, timeout=120)
        finally:
            model.shutdown()
            worker.join()
    sessions = [json.loads(p.read_text(encoding='utf-8-sig')) for p in (data / 'sessions').glob('*.json')]
    if not all(request.get('stream') is True for request in model.requests):
        raise RuntimeError('Expected streaming requests')
    if len(model.requests) != len(CALLS) + 1:
        raise RuntimeError(f'Unexpected number of model requests: {len(model.requests)}; expected {len(CALLS)+1}')
    for i, (name, _, marker) in enumerate(CALLS):
        if name not in [t['function']['name'] for t in model.requests[i].get('tools', [])]:
            raise RuntimeError(f'Missing tool declaration: {name}')
        result = [msg for msg in model.requests[i+1]['messages'] if msg.get('tool_call_id') == f'call{i}']
        if marker not in str(result):
            raise RuntimeError(f'{name}: unexpected result: {str(result)[:500]}')
        print(f'{name}: {marker} OK')
    for doc in ('sample.docx', 'sample.xlsx'):
        with zipfile.ZipFile(workspace / doc) as office:
            if office.testzip() is not None:
                raise RuntimeError(f'Invalid Office archive: {doc}')
    if 'NativeStreamComplete' not in str(sessions) or not (root / 'chat.png').is_file():
        raise RuntimeError('Missing streamed reply or screenshot')
    if user_scope and (workspace / '.pi').exists():
        raise RuntimeError('Unexpected nested .pi directory in the Crafto user root')
    print('SSE response and session persistence OK')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('binary', type=Path)
    parser.add_argument('--user-scope', action='store_true', help='Use the isolated home/.crafto without a project (macOS/Linux)')
    args = parser.parse_args()
    if args.user_scope and os.name != 'posix':
        parser.error('--user-scope requires isolated POSIX HOME')
    with tempfile.TemporaryDirectory(prefix='desktop-aot-') as temp:
        run(args.binary.resolve(strict=True), Path(temp), args.user_scope)
