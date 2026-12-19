'use strict';
// Typed contract for the shared JSON reader and writer. Runs on Windows
// PowerShell 5.1 and on pwsh 7 so the Add-Type path and the .NET tool agree.
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {spawnSync} = require('node:child_process');

// Every case states the CLR type the reader must produce and the text the
// writer must produce from it, so Write(Read(x)) is compared, not just types.
const typed = [
    {json:'1', type:'Int32', written:'1'},
    {json:'-2147483648', type:'Int32', written:'-2147483648'},
    {json:'2147483648', type:'Int64', written:'2147483648'},
    {json:'-9223372036854775808', type:'Int64', written:'-9223372036854775808'},
    {json:'0.5', type:'Decimal', written:'0.5'},
    {json:'-0.25', type:'Decimal', written:'-0.25'},
    {json:'15000', type:'Int32', written:'15000'},
    {json:'1e3', type:'Decimal', written:'1000'},
    {json:'[]', type:'Object[]', written:'[]'},
    {json:'[1,2,3]', type:'Object[]', written:'[1,2,3]'},
    {json:'[1,0.5,"x",true,null]', type:'Object[]', written:'[1,0.5,"x",true,null]'},
    {json:'{}', type:'Dictionary`2', written:'{}'},
    {json:'{"b":2,"a":1}', type:'Dictionary`2', written:'{"b":2,"a":1}'},
    {json:'{"nested":{"list":[1,0.5]}}', type:'Dictionary`2', written:'{"nested":{"list":[1,0.5]}}'},
    {json:'true', type:'Boolean', written:'true'},
    {json:'false', type:'Boolean', written:'false'},
    {json:'null', type:'null', written:'null'},
    {json:'"a\\"b"', type:'String', written:'"a\\"b"'},
    {json:'"line\\nbreak"', type:'String', written:'"line\\nbreak"'},
    {json:'"\\u00e9\\u00c4"', type:'String', written:'"\\u00e9\\u00c4"'},
    // A decimal keeps its scale, so a trailing zero survives the round trip.
    {json:'1.50', type:'Decimal', written:'1.50'},
    // The live path for a missing FirstMs or LastMs on a replay record.
    {json:'{"FirstMs":null,"LastMs":null}', type:'Dictionary`2', written:'{"FirstMs":null,"LastMs":null}'},
    // Raw non-ASCII is accepted on read and escaped on write.
    {json:'"\u00e9"', type:'String', written:'"\\u00e9"'},
    {json:'"\\ud83d\\ude00"', type:'String', written:'"\\ud83d\\ude00"'}
];
const errors = [
    {json:'['.repeat(65)+']'.repeat(65), thrown:'FormatException'},
    {json:'['.repeat(64)+']'.repeat(64), thrown:'none'},
    {json:'{"a":)', thrown:'FormatException'},
    {json:'[1,2', thrown:'FormatException'},
    {json:'tru', thrown:'FormatException'},
    {json:'01', thrown:'FormatException'},
    {json:'[1,]', thrown:'FormatException'},
    {json:'"\\q"', thrown:'FormatException'}
];

const probe = `namespace Bellum {
public static class FastReplayJsonProbe {
    public static string Run(string file) {
        object[] inputs=(object[])FastReplayJson.Read(System.IO.File.ReadAllText(file));
        var text=new System.Text.StringBuilder();
        foreach(object input in inputs) {
            object value=FastReplayJson.Read((string)input);
            text.Append(value==null?"null":value.GetType().Name).Append('\\t').Append(FastReplayJson.Write(value)).Append('\\n');
        }
        return text.ToString();
    }
    public static string Errors(string file) {
        object[] inputs=(object[])FastReplayJson.Read(System.IO.File.ReadAllText(file));
        var text=new System.Text.StringBuilder();
        foreach(object input in inputs) {
            try { FastReplayJson.Read((string)input); text.Append("none\\n"); }
            catch(System.Exception error) { text.Append(error.GetType().Name).Append('\\n'); }
        }
        return text.ToString();
    }
}
}`;

function engine(name) {
    const found = name || 'pwsh';
    if (!['powershell','pwsh'].includes(found)) throw new Error('Unknown engine '+found);
    return found==='powershell' ? 'powershell.exe' : 'pwsh';
}

function main(argv) {
    let name = null;
    for (let i=0; i<argv.length; i++) {
        if (argv[i]==='--engine') name = argv[++i];
        else throw new Error('Unknown option '+argv[i]);
    }
    const scratch = fs.mkdtempSync(path.join(os.tmpdir(),'DrewskiReplayJsonTest-'));
    try {
        const probePath = path.join(scratch,'probe.cs');
        const typedPath = path.join(scratch,'typed.json');
        const errorPath = path.join(scratch,'errors.json');
        fs.writeFileSync(probePath,probe);
        fs.writeFileSync(typedPath,JSON.stringify(typed.map(c=>c.json)));
        fs.writeFileSync(errorPath,JSON.stringify(errors.map(c=>c.json)));
        const source = path.join(__dirname,'..','rpt','FastReplayJson.cs');
        const driver = [
            "$ErrorActionPreference='Stop'",
            "$source=Get-Content -Raw -LiteralPath '"+source+"'",
            "$probe=Get-Content -Raw -LiteralPath '"+probePath+"'",
            'Add-Type -TypeDefinition ($source+$probe)',
            "Write-Output 'RUN'",
            "[Bellum.FastReplayJsonProbe]::Run('"+typedPath+"')",
            "Write-Output 'ERRORS'",
            "[Bellum.FastReplayJsonProbe]::Errors('"+errorPath+"')"
        ].join('\n');
        const encoded = Buffer.from(driver,'utf16le').toString('base64');
        const spawn = spawnSync(engine(name),['-NoProfile','-EncodedCommand',encoded],{encoding:'utf8'});
        if (spawn.error) throw spawn.error;
        if (spawn.status!==0) {
            console.error((spawn.stderr||'')+(spawn.stdout||''));
            console.error('FAIL: the '+engine(name)+' probe exited '+spawn.status);
            return 1;
        }
        const lines = spawn.stdout.replace(/\r/g,'').split('\n');
        const run = lines.indexOf('RUN');
        const errorsAt = lines.indexOf('ERRORS');
        if (run<0 || errorsAt<0) {
            console.error(spawn.stdout);
            console.error('FAIL: the probe did not print both sections');
            return 1;
        }
        const results = lines.slice(run+1,errorsAt).filter(Boolean);
        if (results.length!==typed.length) {
            console.error(spawn.stdout);
            console.error('FAIL: expected '+typed.length+' typed results, got '+results.length);
            return 1;
        }
        let failures = 0;
        typed.forEach((test,index)=>{
            const [type,written] = results[index].split('\t');
            if (type!==test.type || written!==test.written) {
                console.error('FAIL '+test.json+' -> '+results[index]+', expected '+test.type+' '+test.written);
                failures++;
            }
        });
        const thrown = lines.slice(errorsAt+1).filter(Boolean);
        if (thrown.length!==errors.length) {
            console.error(spawn.stdout);
            console.error('FAIL: expected '+errors.length+' error results, got '+thrown.length);
            return 1;
        }
        errors.forEach((test,index)=>{
            if (thrown[index]!==test.thrown) {
                console.error('FAIL '+JSON.stringify(test.json).slice(0,40)+' threw '+thrown[index]+', expected '+test.thrown);
                failures++;
            }
        });
        if (failures) {
            console.error('FAIL: '+failures+' of '+(typed.length+errors.length)+' JSON cases failed');
            return 1;
        }
        console.log('PASS: '+typed.length+' typed cases and '+errors.length+' malformed or depth cases on '+engine(name));
        return 0;
    } finally {
        if (path.dirname(scratch)!==path.resolve(os.tmpdir()) || !/^DrewskiReplayJsonTest-[\w-]+$/.test(path.basename(scratch))) throw new Error('Unexpected scratch path');
        fs.rmSync(scratch,{recursive:true,force:true});
    }
}

try {
    process.exitCode = main(process.argv.slice(2));
} catch (error) {
    console.error('FAIL: '+error.message);
    process.exitCode = 1;
}
