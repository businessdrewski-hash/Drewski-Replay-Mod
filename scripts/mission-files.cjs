'use strict';
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const { spawnSync } = require('node:child_process');
const { openPbo, unpack } = require('../producer/portable/lib/pbo-runtime.cjs');
const { pipeline } = require('node:stream/promises');

const hash = () => crypto.createHash('sha256');
async function digest(file) {
  const h = hash();
  for await (const bytes of fs.createReadStream(file)) h.update(bytes);
  return h.digest('hex');
}
function shell() {
  if (process.platform === 'win32') return {
    file: path.join(process.env.SystemRoot, 'System32', 'WindowsPowerShell', 'v1.0', 'powershell.exe'),
    args: ['-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass']
  };
  return {file: 'pwsh', args: ['-NoLogo', '-NoProfile', '-NonInteractive']};
}
function presentMission(dir, install) {
  if (!fs.statSync(path.join(dir, 'mission.sqm')).isFile()) throw Error('Select an editable mission containing mission.sqm.');
  const script=path.resolve(__dirname,'../recorder/Install-Recorder.ps1');
  const ps=shell();
  const args=[...ps.args,'-File',script,'-MissionPath',dir];
  if(!install)args.push('-RequireInstalled');
  const r=spawnSync(ps.file,args,
    {encoding:'utf8',windowsHide:true});
  if(r.status!==0)throw Error(r.error?.message || r.stderr.trim() || 'Run Install recorder on this mission before exporting it.');
  if(r.stdout.trim())console.log(r.stdout.trim());
}
function samePath(a, b) {
  return process.platform === 'win32' ? a.toLowerCase() === b.toLowerCase() : a === b;
}
function outside(parent, child) {
  const rel = path.relative(parent, child);
  return !!rel && (rel === '..' || rel.startsWith('..' + path.sep) || path.isAbsolute(rel));
}
async function filesBelow(root, folder, entries) {
  for (const item of (await fs.promises.readdir(folder, {withFileTypes:true})).sort((a,b)=>a.name.localeCompare(b.name,'en'))) {
    const full = path.join(folder,item.name);
    if (['.git','.svn','.watch.lock'].includes(item.name.toLowerCase())) continue;
    // Never ship a private signing key or a producer's capture inside a playable source mission.
    if (/\.(?:biprivatekey|rpt|brl)$/i.test(item.name) || /\.aar(?:\.gz)?$/i.test(item.name))
      throw Error('Move recording or private key outside this mission before packaging: ' + item.name);
    if (item.isSymbolicLink()) throw Error('Replace the linked file or folder before packing: ' + full);
    if (item.isDirectory()) await filesBelow(root,full,entries);
    else if (item.isFile()) {
      const size=(await fs.promises.stat(full)).size;
      if (size>0xffffffff) throw Error('File exceeds the PBO member size limit: '+item.name);
      entries.push({name:path.relative(root,full).split(path.sep).join('\\'), full, size});
    }
  }
}
async function pack(source,temp,hook) {
  const files=[]; await filesBelow(source,source,files);
  const h=crypto.createHash('sha1');
  const w=await fs.promises.open(temp,'wx');
  async function write(b, hashed=true) {
    if (hashed) h.update(b);
    for(let i=0;i<b.length;){const n=(await w.write(b,i,b.length-i)).bytesWritten;if(!n)throw Error('Could not finish writing the PBO.');i+=n;}
  }
  try {
    for(const file of files) {const hdr=Buffer.alloc(20);hdr.writeUInt32LE(file.size,16);
      await write(Buffer.from(file.name+'\0'));await write(hdr);}
    await write(Buffer.alloc(21));
    if(hook)await hook(files);
    for(const file of files) {
      let length=0;const dataHash=hash();
      for await(const b of fs.createReadStream(file.full)){length+=b.length;dataHash.update(b);await write(b);}
      if(length!==file.size)throw Error('Mission changed while packing: '+file.name);
      file.digest=dataHash.digest('hex');
    }
    await write(Buffer.concat([Buffer.alloc(1),h.digest()]),false);await w.sync();
  }finally{await w.close();}
  // Detect edits or files appearing/disappearing during export.
  const after=[];await filesBelow(source,source,after);
  if(after.length!==files.length)throw Error('Mission files changed during export. Retry after the editor finishes saving.');
  for(let i=0;i<files.length;i++){
    if(after[i].name!==files[i].name || await digest(after[i].full)!==files[i].digest)
      throw Error('Source changed during export: '+files[i].name);
  }
  console.log('Packed '+files.length+' mission files.');
}
function validateReplay(file){
  const size=fs.statSync(file).size;
  if(size>300*1024*1024)throw Error('This file exceeds the portable viewer export limit of 300 MiB.');
  const items=openPbo(file),sqm=items.find(e=>e.name.toLowerCase()==='mission.sqm');
  if(!sqm || Math.max(sqm.size,sqm.raw)>8*1024*1024 || !unpack(sqm).includes(Buffer.from('"DRPortableDirect"')))
    throw Error('Choose a finished portable replay. For a 3.6.5 PBO use Replay converter.');
  if(!items.some(e=>e.name.toLowerCase()==='replay\\actors.sqf')) throw Error('Replay scripts are missing.');
}
async function commit(temp, dest) {
  const expected=await digest(temp);
  const same=async()=>fs.existsSync(dest) && fs.statSync(dest).isFile() && await digest(dest)===expected;
  if(await same()){console.log('Identical file already installed: '+dest);return;}
  if(fs.existsSync(dest))throw Error('A different file already exists. Choose another destination: '+dest);
  if(process.platform==='win32'){
    // File.Move fails atomically if another job creates the destination, including on volumes without hard links.
    const ps=shell();
    const r=spawnSync(ps.file,[...ps.args,'-Command',
      "$ErrorActionPreference='Stop'; [System.IO.File]::Move($env:DR_STAGE,$env:DR_FINAL)"],
      {encoding:'utf8',windowsHide:true,env:{...process.env,DR_STAGE:temp,DR_FINAL:dest}});
    if(r.status!==0 && !await same())throw Error(r.error?.message || r.stderr.trim() || 'Could not publish the verified file.');
  }else{
    // A hard link refuses an existing destination atomically on one filesystem.
    try{fs.linkSync(temp,dest);fs.unlinkSync(temp);}
    catch(error){
      if(error.code==='EEXIST'){if(!await same())throw Error('Could not publish the verified file.');}
      else if(error.code==='EXDEV'||error.code==='EPERM')fs.copyFileSync(temp,dest,fs.constants.COPYFILE_EXCL);
      else throw error;
    }
  }
  console.log('SHA-256 '+expected+'\n'+dest);
}
async function main([mode, input, directory]) {
  if(!['pack','prepare','install'].includes(mode)||!input||!directory)throw Error('Expected prepare, pack or install with a source and a destination.');
  const packing=mode!=='install';
  const source=await fs.promises.realpath(input);
  const name=path.basename(source)+(packing?'.pbo':'');
  if(!/^.+\.[\w-]+\.pbo$/i.test(name))throw Error('Keep the mission.Terrain name, including the terrain suffix.');
  let parent=path.resolve(directory);
  // Resolve existing ancestors before creating any output below a possible alias to the source folder.
  let existing=parent;while(!fs.existsSync(existing))existing=path.dirname(existing);
  parent=path.join(await fs.promises.realpath(existing),path.relative(existing,parent));
  if(packing){if(!outside(source,parent))throw Error('Choose a destination outside the editable mission.');presentMission(source,mode==='prepare');}
  else validateReplay(source);
  await fs.promises.mkdir(parent,{recursive:true});
  const dest=path.join(parent,name);
  if(mode==='install'&&samePath(source,dest)){console.log('Already installed and verified: '+dest);return;}
  const temp=path.join(parent,'.drewski-'+crypto.randomUUID()+'.tmp');
  try{
    if(packing)await pack(source,temp);
    else {await pipeline(fs.createReadStream(source),fs.createWriteStream(temp,{flags:'wx'}));
      if(await digest(source)!==await digest(temp))throw Error('Copied replay checksum differs.');validateReplay(temp);}
    await commit(temp,dest);
  }finally{await fs.promises.rm(temp,{force:true});}
}
if(require.main===module)main(process.argv.slice(2)).catch(e=>{console.error(e.message);process.exitCode=1;});
module.exports={main,pack};
