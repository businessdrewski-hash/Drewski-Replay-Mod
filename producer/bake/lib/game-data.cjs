const fs=require('node:fs'),path=require('node:path');
// The Windows client and server ship Addons; the Linux server package ships
// addons. Prefer the documented spelling, then match the folder
// case-insensitively. When neither exists the preferred path is returned, so
// the read that follows fails with the path a user can act on.
function addonsDirectory(root){
 const preferred=path.join(root,'Addons');
 if(fs.existsSync(preferred))return preferred;
 let entries=[];
 try{entries=fs.readdirSync(root,{withFileTypes:true});}catch{return preferred;}
 for(const entry of entries)if(entry.isDirectory()&&entry.name.toLowerCase()==='addons')return path.join(root,entry.name);
 return preferred;
}
function animationsFile(root){
 return path.join(addonsDirectory(root),'anims_f_data.pbo');
}
module.exports={addonsDirectory,animationsFile};
