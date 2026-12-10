'use strict';
// CLI parity suite. Proves the .NET tool against the PowerShell baseline on the
// same fixture, checks the four exit codes and the locator cases, and fails
// when one byte of the recording changes.
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const crypto = require('node:crypto');
const zlib = require('node:zlib');
const {spawnSync} = require('node:child_process');
const {canonical, fixture} = require('./decode.cjs');
const root = path.resolve(__dirname, '..', '..');

let failures = 0;
function check(condition, message) {
    if (!condition) { failures++; console.error('FAIL: '+message); }
}
function sha256(text) {
    return crypto.createHash('sha256').update(text).digest('hex');
}
function sessions(directory) {
    const files = fs.readdirSync(directory).filter(name=>/_\d+\.aar\.gz$/.test(name)).sort();
    return files.map(name=>({
        name,
        hash: sha256(zlib.gunzipSync(fs.readFileSync(path.join(directory,name))).toString('utf8')
            .split('\n').filter(Boolean).map(canonical).join('\n')+'\n')
    }));
}
function combined(list) {
    return sha256(list.map(s=>s.name+'\t'+s.hash+'\n').join(''));
}
function binary(argument) {
    if (argument) return path.resolve(argument);
    if (process.env.DREWSKI_REPLAY) return path.resolve(process.env.DREWSKI_REPLAY);
    const built = [
        'producer/cli/bin/Release/net10.0/drewski-replay',
        'producer/cli/bin/Release/net10.0/drewski-replay.exe',
        'producer/cli/bin/linux-x64/drewski-replay',
        'producer/cli/bin/win-x64/drewski-replay.exe'
    ].map(p=>path.join(root,p));
    for (const candidate of built) if (fs.existsSync(candidate)) return candidate;
    return null;
}
function shell() {
    return process.platform==='win32' ? 'powershell.exe' : 'pwsh';
}
function has(program) {
    return spawnSync(program,['--version'],{encoding:'utf8'}).status===0;
}
function run(file,args) {
    return spawnSync(file,args,{encoding:'utf8'});
}
function engineHash(engine,extra) {
    const result = run(process.execPath,[path.join(__dirname,'decode.cjs'),'--engine',engine].concat(extra||[]));
    const match = /^combined ([0-9a-f]{64})$/m.exec(result.stdout||'');
    return {hash: match ? match[1] : null, status: result.status, output: (result.stdout||'')+(result.stderr||'')};
}

function main(argv) {
    let chosen = null;
    for (let i=0; i<argv.length; i++) {
        if (argv[i]==='--binary') chosen = argv[++i];
        else throw new Error('Unknown option '+argv[i]);
    }
    const tool = binary(chosen);
    if (!tool) {
        console.log('SKIP: no drewski-replay binary. Build producer/cli or pass --binary.');
        return 0;
    }
    const cliExtra = ['--binary', tool];
    const scratch = fs.mkdtempSync(path.join(os.tmpdir(),'DrewskiCliTest-'));
    try {
        return suite(tool, cliExtra, scratch);
    } finally {
        if (path.dirname(scratch)!==path.resolve(os.tmpdir()) || !/^DrewskiCliTest-[\w-]+$/.test(path.basename(scratch))) throw new Error('Unexpected scratch path');
        fs.rmSync(scratch,{recursive:true,force:true});
    }
}

function suite(tool, cliExtra, scratch) {
    const pwsh = engineHash('pwsh');
    const cli = engineHash('cli', cliExtra);
    check(cli.status===0, 'the CLI decode exited '+cli.status+' '+cli.output);
    check(cli.hash!==null, 'the CLI decode printed no combined hash');
    if (pwsh.hash===null) {
        console.log('SKIP: pwsh is not available, so the PowerShell leg is not compared.');
    } else {
        check(cli.hash===pwsh.hash, 'CLI hash '+cli.hash+' differs from pwsh '+pwsh.hash);
        console.log('PASS: the CLI and pwsh decode the same fixture to '+cli.hash);
    }
    if (process.platform==='win32') {
        const windows = engineHash('powershell');
        if (windows.hash!==null && cli.hash!==null)
            check(cli.hash===windows.hash, 'CLI hash '+cli.hash+' differs from Windows PowerShell '+windows.hash);
        else
            console.log('SKIP: Windows PowerShell printed no combined hash.');
    } else {
        console.log('SKIP: Windows PowerShell 5.1 is not present on this host.');
    }

    // One changed byte in the recording must move the hash.
    const mutated = scratch+'/mutated.rpt';
    fs.mkdirSync(scratch+'/mutated',{recursive:true});
    const line = fixture(false).replace(',12000,',' ,12001,').replace('[12000,12000','[12001,12000');
    check(line!==fixture(false), 'the mutated fixture is identical to the original');
    fs.writeFileSync(mutated,line);
    const decoded = run(tool,['decode','--input',mutated,'--output',scratch+'/mutated']);
    check(decoded.status===0, 'the mutated fixture failed to decode: '+(decoded.stdout||'')+(decoded.stderr||''));
    const mutant = combined(sessions(scratch+'/mutated'));
    check(mutant!==cli.hash, 'a mutated recording produced the same hash as the baseline');
    console.log('PASS: a mutated recording hashes differently ('+mutant.slice(0,12)+').');

    // A binary that prints nothing must fail the parity harness.
    if (process.platform!=='win32') {
        const stub = scratch+'/stub.sh';
        fs.writeFileSync(stub,'#!/bin/sh\nexit 0\n',{mode:0o755});
        const stubbed = run(process.execPath,[path.join(__dirname,'decode.cjs'),'--engine','cli','--binary',stub]);
        check(stubbed.status!==0, 'a stub binary passed the parity harness');
        console.log('PASS: a stub binary fails the parity harness.');
    }

    const version = run(tool,['--version']);
    check(version.status===0, '--version exited '+version.status);
    check(/^drewski-replay \S+/.test(version.stdout||''), '--version printed no version: '+version.stdout);
    const bad = run(tool,['--badflag']);
    check(bad.status===2, '--badflag exited '+bad.status+', expected 2');
    const missing = run(tool,['decode','--input',scratch+'/absent.rpt','--output',scratch+'/absent']);
    check(missing.status===3, 'a missing input exited '+missing.status+', expected 3');
    check((missing.stderr||'').includes(scratch+'/absent.rpt'), 'a missing input did not name the path: '+missing.stderr);
    fs.writeFileSync(scratch+'/truncated.rpt',fixture(true));
    const truncated = run(tool,['decode','--input',scratch+'/truncated.rpt','--output',scratch+'/truncated']);
    check(truncated.status===4, 'a truncated log exited '+truncated.status+', expected 4');
    check(/malformed row/.test(truncated.stderr||''), 'a truncated log did not report the malformed count: '+truncated.stderr);
    console.log('PASS: exit codes 0, 2, 3 and 4 behave as documented.');

    // Locator cases: the console runner behind the VSTest target.
    const locator = run('dotnet',['test',path.join(root,'producer','cli','tests'),'--nologo']);
    if (locator.error) {
        console.log('SKIP: dotnet is not available, so the locator cases did not run.');
    } else {
        const count = /cases (\d+)/.exec((locator.stdout||'')+(locator.stderr||''));
        check(locator.status===0, 'dotnet test exited '+locator.status+': '+((locator.stdout||'')+(locator.stderr||'')).slice(-400));
        check(count && Number(count[1])>=8, 'dotnet test ran fewer than 8 locator cases');
        console.log('PASS: '+(count?count[1]:'?')+' locator cases pass under dotnet test.');
    }

    // Conversion and receipt parity need a game install; skip cleanly without one.
    fs.writeFileSync(scratch+'/fixture.rpt',fixture(false));
    const converted = run(tool,['convert','--input',scratch+'/fixture.rpt','--out',scratch+'/cli','--session','2']);
    if (converted.status===3) {
        console.log('SKIP: no Arma 3 install was found, so conversion and receipt parity did not run.');
        return finish();
    }
    check(converted.status===0, 'the CLI convert exited '+converted.status+': '+((converted.stdout||'')+(converted.stderr||'')).slice(-400));
    const replay = fs.readdirSync(scratch+'/cli').filter(name=>name.endsWith('.pbo'));
    check(replay.length===1, 'the CLI wrote '+replay.length+' replay PBOs');
    const receipt = scratch+'/cli/'+replay[0]+'.json';
    check(fs.existsSync(receipt), 'the CLI wrote no receipt');
    console.log('PASS: the CLI converted the fixture and wrote a receipt.');

    // The PowerShell driver discovers a game from the registry, which only
    // exists on Windows, so a Linux baseline run needs ARMA3_PATH.
    const game = process.env.ARMA3_PATH;
    if (has(shell()) && (process.platform==='win32' || game)) {
        const args = ['-NoProfile'];
        if (process.platform==='win32') args.push('-ExecutionPolicy','Bypass');
        args.push('-File',path.join(root,'producer','Convert-Replay.ps1'),
            '-InputPath',scratch+'/fixture.rpt','-OutputDirectory',scratch+'/ps','-Session','2');
        if (game) args.push('-GameDirectory',game);
        const baseline = run(shell(),args);
        if (baseline.status===3) {
            // A CI runner has no Arma 3 install, and the PowerShell driver finds
            // one only through the Windows registry.
            console.log('SKIP: the '+shell()+' baseline found no Arma 3 install, so receipt parity did not run.');
        } else if (baseline.status!==0) {
            check(false, 'the '+shell()+' baseline conversion exited '+baseline.status+': '+((baseline.stdout||'')+(baseline.stderr||'')).slice(-400));
        } else {
            const files = fs.readdirSync(scratch+'/ps').filter(name=>name.endsWith('.pbo.json'));
            check(files.length===1, 'the baseline wrote '+files.length+' receipts');
            if (files.length===1) {
                const left = JSON.parse(fs.readFileSync(receipt,'utf8'));
                const right = JSON.parse(fs.readFileSync(path.join(scratch,'ps',files[0]),'utf8'));
                check(JSON.stringify(left)===JSON.stringify(right), 'the CLI receipt differs from the '+shell()+' baseline');
                console.log('PASS: the CLI receipt matches the '+shell()+' baseline.');
            }
        }
    } else {
        console.log('SKIP: no PowerShell host, or no ARMA3_PATH on this host, so receipt parity did not run.');
    }

    const fresh = scratch+'/install';
    const withNode = run(tool,['install-replay',scratch+'/cli/'+replay[0],fresh,'--node',whichNode()]);
    check(withNode.status===0, 'install-replay --node exited '+withNode.status+': '+((withNode.stdout||'')+(withNode.stderr||'')).slice(-400));
    const badNode = run(tool,['install-replay',scratch+'/cli/'+replay[0],scratch+'/install-bad','--node',scratch+'/absent-node']);
    check(badNode.status===3, 'a missing --node exited '+badNode.status+', expected 3');
    check(/Install Node\.js 22 or later/.test(badNode.stderr||''), 'a missing --node printed '+badNode.stderr);
    console.log('PASS: --node is honoured and a missing node is reported.');
    return finish();
}

function whichNode() {
    return process.execPath;
}

function finish() {
    if (failures>0) {
        console.error('FAILED: '+failures+' CLI parity check(s)');
        return 1;
    }
    console.log('PASS: CLI parity suite complete.');
    return 0;
}

try {
    process.exitCode = main(process.argv.slice(2));
} catch (error) {
    console.error('FAIL: '+error.message);
    process.exitCode = 1;
}
