'use strict';
// Decode parity harness. One synthetic BAR1| log, three decode engines
// (Windows PowerShell 5.1, pwsh 7 and the .NET tool) and one combined hash.
// No Arma 3 install and no export step are used: the decoder alone is tested.
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const crypto = require('node:crypto');
const zlib = require('node:zlib');
const {spawnSync} = require('node:child_process');

// Same recorder rows as producer/tests/smoke.cjs, including every vehicle width.
const sharedPrefix = 'QA_'+'x'.repeat(45);
const vehicleLayouts = [32,96,97,104,107,256].map(n=>[
    Array.from({length:n},(_,i)=>i<n-3?'channel_'+i:['brd:door','bru:canopy','brg:gear'][i-n+3]),
    Array.from({length:n},(_,i)=>i*19-500)
]);
function session(name) {
    const chars = s => [...s].map(c=>c.codePointAt(0));
    const state = [true,0,'HEALTHY','STAND','amovpercmstpsraswrfldnon',false,false,false,false,false,-1,[],
        'arifle_MX_F','arifle_MX_F','Single',false,false,true,false,false,true,false,false,-1,'TEST_medicalGesture'];
    const chunks = JSON.stringify(state).match(/.{1,128}/g);
    const rows = [
        ['session',2,chars('VR'),chars(name),8192,[2026,1,2,3,4,5,6],0.5,true],
        ['replaySchema',1,0.1,15000,2],
        ['entity',0,0,0,1,chars('Test subject'),chars('B_Soldier_F'),true],
        ...chunks.map((chunk,i)=>['rs',0,0,3,1,0,i,chunks.length,chars(chunk)])
    ];
    for (let t=0; t<=1000; t+=100) rows.push(['rm',t,0,12000+t,12000,0,1000,0,0,0,10000,0,0,0,10000,0,10000,0,t,-1,1000,0,9000,-4400,1000,0]);
    for (const [index,suffix] of ['_alpha','_beta'].entries()) {
        const id=index+1;
        rows.push(['entity',0,id,1,1,chars(sharedPrefix),chars(sharedPrefix),false]);
        const identity = JSON.stringify([sharedPrefix+suffix,'Label '+suffix,'2:'+id]);
        rows.push(['rs',0,id,3,1,4,0,1,chars(identity)]);
        rows.push(['rm',100,id,12000,12000,0,0,0,0,0,10000,0,0,0,10000,0,10000,0]);
    }
    for (const [i,pair] of vehicleLayouts.entries()) {
        const parts=JSON.stringify(pair).match(/.{1,128}/g);
        parts.forEach((s,p)=>rows.push(['rs',200+i*100,1,3,10+i,5,p,parts.length,chars(s)]));
    }
    rows.push(['end',16000,0]);
    return rows.map((row,i)=>'BAR1|'+JSON.stringify([i,row])).join('\n')+'\n';
}
function fixture(truncate) {
    const text = session('Synthetic One')+session('Synthetic Two');
    return truncate ? text.slice(0,-40) : text;
}

// Canonical JSON keeps integer and decimal lexemes apart and sorts object keys,
// so a formatting or key-order change cannot mask a value change.
function canonical(text) {
    let i = 0;
    const invalid = () => { throw new Error('Invalid JSON at offset '+i); };
    const space = () => { while (i<text.length && ' \t\r\n'.includes(text[i])) i++; };
    function literal(word, out) {
        if (!text.startsWith(word,i)) invalid();
        i += word.length;
        return out;
    }
    function string() {
        const start = i++;
        while (i<text.length) {
            if (text[i]==='\\') { i += 2; continue; }
            if (text[i++]==='"') return JSON.parse(text.slice(start,i));
        }
        return invalid();
    }
    function number() {
        const match = /^-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][-+]?\d+)?/.exec(text.slice(i));
        if (!match) return invalid();
        i += match[0].length;
        if (!/[.eE]/.test(match[0])) return BigInt(match[0]).toString();
        const value = String(Number(match[0]));
        return /[.eE]/.test(value) ? value : value+'.0';
    }
    function value() {
        space();
        const c = text[i];
        if (c==='{') {
            i++; space();
            if (text[i]==='}') { i++; return '{}'; }
            const members = [];
            for (;;) {
                space();
                if (text[i]!=='"') invalid();
                const key = string();
                space();
                if (text[i++]!==':') invalid();
                members.push([key, value()]);
                space();
                const end = text[i++];
                if (end==='}') break;
                if (end!==',') invalid();
            }
            members.sort((a,b)=>a[0]<b[0]?-1:a[0]>b[0]?1:0);
            return '{'+members.map(([key,out])=>JSON.stringify(key)+':'+out).join(',')+'}';
        }
        if (c==='[') {
            i++; space();
            if (text[i]===']') { i++; return '[]'; }
            const items = [];
            for (;;) {
                items.push(value());
                space();
                const end = text[i++];
                if (end===']') break;
                if (end!==',') invalid();
            }
            return '['+items.join(',')+']';
        }
        if (c==='"') return JSON.stringify(string());
        if (c==='t') return literal('true','true');
        if (c==='f') return literal('false','false');
        if (c==='n') return literal('null','null');
        return number();
    }
    const out = value();
    space();
    if (i!==text.length) invalid();
    return out;
}

function readSessions(directory) {
    const files = fs.readdirSync(directory).filter(name=>/_\d+\.aar\.gz$/.test(name)).sort();
    if (!files.length) throw new Error('The decoder wrote no session files');
    return files.map(name=>{
        const raw = zlib.gunzipSync(fs.readFileSync(path.join(directory,name))).toString('utf8');
        const lines = raw.split('\n').filter(line=>line.length);
        let malformed = 0;
        for (const line of lines) {
            const out = canonical(line);
            if (out.startsWith('["quality",')) {
                const count = /"malformed":(\d+)/.exec(out);
                if (!count) throw new Error('Quality record without a malformed count: '+out);
                malformed += Number(count[1]);
            }
        }
        const hash = crypto.createHash('sha256').update(lines.map(canonical).join('\n')+'\n').digest('hex');
        return {name, hash, malformed};
    });
}

function options(argv) {
    const found = {engine:'pwsh', fixture:null, binary:null, truncate:false, fixtureOnly:false};
    for (let i=0; i<argv.length; i++) {
        const flag = argv[i];
        const next = () => {
            if (i+1>=argv.length) throw new Error(flag+' needs a value');
            return argv[++i];
        };
        if (flag==='--engine') found.engine = next();
        else if (flag==='--fixture') found.fixture = next();
        else if (flag==='--binary') found.binary = next();
        else if (flag==='--truncate') found.truncate = true;
        else if (flag==='--fixture-only') found.fixtureOnly = true;
        else throw new Error('Unknown option '+flag);
    }
    if (!['powershell','pwsh','cli'].includes(found.engine)) throw new Error('Unknown engine '+found.engine);
    return found;
}

function resolveCli(explicit) {
    if (explicit) return fs.existsSync(explicit) ? path.resolve(explicit) : null;
    for (const directory of (process.env.PATH||'').split(path.delimiter)) {
        if (!directory) continue;
        for (const name of process.platform==='win32' ? ['drewski-replay.exe','drewski-replay'] : ['drewski-replay']) {
            const candidate = path.join(directory,name);
            if (fs.existsSync(candidate)) return candidate;
        }
    }
    return null;
}

function decode(engine, binary, input, output) {
    if (engine==='cli') return spawnSync(binary,['decode','--input',input,'--output',output],{encoding:'utf8'});
    const script = path.join(__dirname,'..','Decode-Rpt.ps1');
    const args = ['-NoProfile'];
    if (engine==='powershell') args.push('-ExecutionPolicy','Bypass');
    args.push('-File',script,'-InputPath',input,'-OutputDirectory',output);
    return spawnSync(engine==='powershell' ? 'powershell.exe' : 'pwsh',args,{encoding:'utf8'});
}

function main() {
    const found = options(process.argv.slice(2));
    if (found.fixtureOnly) {
        const target = found.fixture ? path.resolve(found.fixture) : path.join(fs.mkdtempSync(path.join(os.tmpdir(),'DrewskiReplayDecodeFixture-')),'synthetic.rpt');
        fs.mkdirSync(path.dirname(target),{recursive:true});
        fs.writeFileSync(target,fixture(found.truncate));
        console.log(target);
        return 0;
    }
    let binary = null;
    if (found.engine==='cli') {
        binary = resolveCli(found.binary);
        if (!binary) {
            console.log('SKIP: no drewski-replay binary. Build producer/cli or pass --binary.');
            return 0;
        }
    }
    const scratch = fs.mkdtempSync(path.join(os.tmpdir(),'DrewskiReplayDecodeTest-'));
    try {
        const input = path.join(scratch,'synthetic.rpt');
        const output = path.join(scratch,'decoded');
        fs.writeFileSync(input,fixture(found.truncate));
        const result = decode(found.engine,binary,input,output);
        if (result.error) throw result.error;
        if (result.status!==0) {
            console.error((result.stderr||'')+(result.stdout||''));
            console.error('FAIL: the '+found.engine+' decoder exited '+result.status);
            return 1;
        }
        const sessions = readSessions(output);
        const malformed = sessions.reduce((total,s)=>total+s.malformed,0);
        for (const s of sessions) console.log(s.name+' '+s.hash);
        const combined = crypto.createHash('sha256')
            .update(sessions.map(s=>s.name+'\t'+s.hash+'\n').join('')).digest('hex');
        console.log('sessions '+sessions.length);
        console.log('malformed '+malformed);
        console.log('combined '+combined);
        if (malformed!==0) {
            console.error('FAIL: the decoder reported '+malformed+' malformed rows');
            return 1;
        }
        return 0;
    } finally {
        if (path.dirname(scratch)!==path.resolve(os.tmpdir()) || !/^DrewskiReplayDecodeTest-[\w-]+$/.test(path.basename(scratch))) throw new Error('Unexpected scratch path');
        fs.rmSync(scratch,{recursive:true,force:true});
    }
}

if (require.main===module) {
    try {
        process.exitCode = main();
    } catch (error) {
        console.error('FAIL: '+error.message);
        process.exitCode = 1;
    }
}
module.exports = {canonical, fixture};
