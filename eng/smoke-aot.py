#!/usr/bin/env python3
"""Run the desktop binary against isolated SSE and verify MAF capabilities."""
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


def fixtures(root):
    workspace = root / 'workspace'
    config = workspace / '.crafto'
    config.mkdir(parents=True)
    server = root / 'echo.cjs'
    server.write_text('''require('readline').createInterface({input:process.stdin}).on('line', line => {
      const {id,method,params} = JSON.parse(line);
      if (id === undefined) return;
      let result = {};
      if (method === 'initialize') result = { protocolVersion:params.protocolVersion, capabilities:{tools:{}}, serverInfo:{name:'demo',version:'1.0'} };
      else if (method === 'tools/list') result = {tools:[{name:'echo', description:'Echo text',
        inputSchema:{type:'object', properties:{text:{type:'string'}},required:['text']}}]};
      else if (method === 'tools/call') result = {content:[{type:'text', text:'mcp:' + params.arguments.text}]};
      else { console.log(JSON.stringify({jsonrpc:'2.0',id,error:{code:-32601,message:'Method not found'}})); return; }
      console.log(JSON.stringify({jsonrpc:'2.0',id,result}));
    });''', encoding='utf-8')
    node = shutil.which('node')
    if not node:
        raise RuntimeError('Node.js is required for the local stdio fixture')
    write_json(config / 'mcp.json', {'mcpServers': {'demo': {'command': node, 'args': [str(server)], 'exposure': 'direct'}}})
    document_fixtures(workspace)
    return workspace


# Fixed calls only: the local server never executes instructions from the request.
CALLS = [
    ('write_document', {'path': 'sample.docx', 'content': '# NativeDocMarker'}, 'sample.docx'),
    ('read_document', {'path': 'sample.docx'}, 'NativeDocMarker'),
    ('write_document', {'path': 'sample.xlsx', 'content': '| Column |\n|---|\n| NativeSheetMarker |'}, 'sample.xlsx'),
    ('read_document', {'path': 'sample.xlsx'}, 'NativeSheetMarker'),
    ('read_document', {'path': 'sample.pdf'}, 'NativePdfMarker'),
    ('read_document', {'path': 'sample.pptx'}, 'NativeSlideMarker'),
]


class Model(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def do_POST(self):
        if self.path != self.server.expected_path:
            self.send_error(404)
            return
        req = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        index = len(self.server.requests)
        self.server.requests.append(req)
        if self.server.expected_path.endswith('/messages'):
            self.send_anthropic(index)
            return
        if index < len(self.server.calls):
            name, args, _ = self.server.calls[index]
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

    def send_anthropic(self, index):
        if self.headers.get('x-api-key') != 'local-only' or not self.headers.get('anthropic-version'):
            self.send_error(401)
            return
        self.send_response(200)
        self.send_header('Content-Type', 'text/event-stream')
        self.end_headers()

        def event(kind, **payload):
            self.wfile.write(f'event: {kind}\ndata: {json.dumps(dict(payload, type=kind))}\n\n'.encode())

        event('message_start', message={'id': f'msg_{index}', 'type': 'message', 'role': 'assistant',
              'model': 'aot-test', 'content': [], 'stop_reason': None, 'stop_sequence': None,
              'usage': {'input_tokens': 5, 'output_tokens': 0}})
        if index < len(self.server.calls):
            name, args, _ = self.server.calls[index]
            event('content_block_start', index=0, content_block={
                'type': 'tool_use', 'id': f'call{index}', 'name': name, 'input': {}})
            content = args if isinstance(args, str) else json.dumps(args)
            for part in (content[:8], content[8:]):
                event('content_block_delta', index=0, delta={'type': 'input_json_delta', 'partial_json': part})
            stop = 'tool_use'
        else:
            event('content_block_start', index=0, content_block={'type': 'text', 'text': ''})
            for part in ('NativeStream', 'Complete'):
                event('content_block_delta', index=0, delta={'type': 'text_delta', 'text': part})
            stop = 'end_turn'
        event('content_block_stop', index=0)
        event('message_delta', delta={'stop_reason': stop, 'stop_sequence': None}, usage={'output_tokens': 3})
        event('message_stop')


def run(binary, root, protocol, capabilities):
    workspace = fixtures(root)
    data = root / 'data'
    data.mkdir()
    # Only the temporary settings and local fixtures get unattended tool approval.
    env = {key: os.environ[key] for key in ('PATH', 'LANG', 'TMPDIR', 'SystemRoot', 'WINDIR', 'DOTNET_ROOT') if key in os.environ}
    for key in ('HOME', 'PI_CODING_AGENT_DIR', 'APPDATA', 'LOCALAPPDATA', 'USERPROFILE'):
        folder = root / key
        folder.mkdir()
        env[key] = str(folder)
    with HTTPServer(('127.0.0.1', 0), Model) as model:
        model.requests = []
        anthropic = protocol == 'AnthropicMessages'
        model.expected_path = '/gateway/v1/messages' if anthropic else '/v1/chat/completions'
        model.calls = list(CALLS)
        profile = {'id': 'fixture', 'provider': 'Custom', 'model': 'aot-test', 'apiKey': 'local-only',
                   'baseUrl': f'http://127.0.0.1:{model.server_port}' + ('/gateway/v1' if anthropic else '/v1'),
                   'protocol': protocol}
        settings = {'models': [profile], 'activeModelId': 'fixture', 'permission': 'FullAccess',
                    'workspacePath': str(workspace), 'trustWorkspace': True}
        launch_args = ['--run', 'Local integration test']
        if capabilities and anthropic:
            model.calls.extend([
                ('write_file', '{"path":"must-not-exist.txt","content":"fixture-invalid-marker', '无效的工具参数'),
                ('write_file', {'path': 'retried.txt', 'content': 'fixed'}, 'retried.txt'),
            ])
        if capabilities:
            (workspace / 'AGENTS.md').write_text('NativeWorkspaceGuidance', encoding='utf-8')
            skill = workspace / '.crafto' / 'skills' / 'native-fixture'
            skill.mkdir(parents=True)
            (skill / 'SKILL.md').write_text('---\nname: native-fixture\ndescription: fixed test skill\n---\nNativeSkillMarker', encoding='utf-8')
            (workspace / 'not-opened.app').mkdir()
            model.calls.extend([
                ('open_path', {'path': 'not-opened.app'}, 'open_path 只允许'),
                ('fetch_url', {'url': 'http://127.0.0.1/'}, '公开 HTTP(S)'),
                ('write', {'path': 'aot.txt', 'content': 'file marker'}, 'aot.txt'),
                ('edit', {'path': 'aot.txt', 'oldText': 'file', 'newText': 'edited'}, 'aot.txt'),
                ('read', {'path': 'aot.txt'}, 'edited marker'),
                ('load_skill', {'name': 'native-fixture'}, 'NativeSkillMarker'),
                ('mcp__demo__echo', {'text': 'stdio-ok'}, 'mcp:stdio-ok'),
            ])
            profile['contextWindow'] = 16_000
            settings.update({'startupPage': 'last', 'lastSessionId': 'compaction-fixture', 'maxTokens': 512})
            (data / 'sessions').mkdir()
            write_json(data / 'sessions' / 'compaction-fixture.json', {
                'id': 'compaction-fixture', 'title': 'Compaction fixture', 'workspacePath': str(workspace),
                'entries': [{'kind': 'User', 'text': 'CompactionOldMarker ' + 'x' * 80000},
                            {'kind': 'Assistant', 'text': 'Old response'},
                            {'kind': 'User', 'text': 'Recent user'}, {'kind': 'Assistant', 'text': 'Recent response'}],
            })
            launch_args += ['--run-in-session', 'compaction-fixture']
        write_json(data / 'settings.json', settings)
        worker = Thread(target=model.serve_forever, daemon=True)
        worker.start()
        try:
            subprocess.run([str(binary), '--data-dir', str(data), *launch_args,
                            '--wait', '800', '--screenshot', str(root / 'chat.png')],
                           cwd=workspace, env=env, check=True, timeout=120)
        finally:
            model.shutdown()
            worker.join()
    sessions = [json.loads(p.read_text(encoding='utf-8-sig')) for p in (data / 'sessions').glob('*.json')]
    if not all(request.get('stream') is True for request in model.requests):
        raise RuntimeError('Expected streaming requests')
    if len(model.requests) != len(model.calls) + 1:
        errors = [entry.get('error') for session in sessions for entry in session.get('entries', []) if entry.get('error')]
        raise RuntimeError(f'Unexpected number of model requests: {len(model.requests)}; expected {len(model.calls)+1}; {errors}')
    first_messages = model.requests[0]['messages']
    if sum(m['role'] == 'user' and 'Local integration test' in str(m) for m in first_messages) != 1:
        raise RuntimeError('Current prompt was duplicated or missing in model history')
    def tool_names(request):
        return [tool['name'] if anthropic else tool['function']['name'] for tool in request.get('tools', [])]

    if capabilities and ('CompactionOldMarker' in str(first_messages) or 'Recent user' not in str(first_messages)
                         or 'CompactionOldMarker' not in str(sessions)):
        raise RuntimeError('Expected old model context trimmed and full session history preserved')
    if capabilities:
        instructions = str(model.requests[0].get('system', first_messages))
        for marker in ('本轮实际能力', '权限：完全访问', 'native-fixture', 'mcp__demo__echo', '本轮由用户选择的工作模式：craft', 'NativeWorkspaceGuidance'):
            if marker not in instructions:
                raise RuntimeError(f'MAF capability inventory is missing: {marker}')
    for i, (name, _, marker) in enumerate(model.calls):
        if name not in tool_names(model.requests[i]):
            raise RuntimeError(f'Missing tool declaration: {name}')
        messages = model.requests[i+1]['messages']
        if anthropic:
            result = [block for msg in messages for block in msg['content'] if isinstance(block, dict)
                      and block.get('tool_use_id') == f'call{i}']
        else:
            result = [msg for msg in messages if msg.get('tool_call_id') == f'call{i}']
        if anthropic and isinstance(model.calls[i][1], str):
            if not any(block.get('is_error') is True for block in result) or 'fixture-invalid-marker' in str(messages):
                raise RuntimeError('Malformed call was not returned as a sanitized tool error')
            if (workspace / 'must-not-exist.txt').exists() or (workspace / 'retried.txt').read_text() != 'fixed':
                raise RuntimeError('Malformed or retried tool call produced unexpected file changes')
        if marker not in str(result):
            raise RuntimeError(f'{name}: unexpected result: {str(result)[:500]}')
        print(f'{name}: {marker} OK')
    for doc in ('sample.docx', 'sample.xlsx'):
        with zipfile.ZipFile(workspace / doc) as office:
            if office.testzip() is not None:
                raise RuntimeError(f'Invalid Office archive: {doc}')
    if 'NativeStreamComplete' not in str(sessions) or not (root / 'chat.png').is_file():
        raise RuntimeError('Missing streamed reply or screenshot')
    print('SSE response and session persistence OK')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('binary', type=Path)
    parser.add_argument('--protocol', choices=('OpenAiCompatible', 'AnthropicMessages'), default='OpenAiCompatible')
    parser.add_argument('--capabilities', action='store_true', help='include MAF Skills, MCP, file tools and compaction')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='desktop-aot-') as temp:
        run(args.binary.resolve(strict=True), Path(temp).resolve(), args.protocol, args.capabilities)
