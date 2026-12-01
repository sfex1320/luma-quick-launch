/** Validation only for inert legacy JSON: same bounded PNG envelope as native LegacyEntryPreferences; no network or file paths. */
export function isTaskbarIcon(value:string):boolean {
 if(value.length>32768 || !/^data:image\/png;base64,[A-Za-z0-9+/]+={0,2}$/.test(value))return false;
 try {
  const raw=atob(value.slice(22)),b=Uint8Array.from(raw,c=>c.charCodeAt(0)),view=new DataView(b.buffer);
  if(b.length<33||raw.slice(0,8)!=='\x89PNG\r\n\x1a\n'||view.getUint32(8)!==13||raw.slice(12,16)!=='IHDR')return false;
  const w=view.getUint32(16),h=view.getUint32(20);if(w<1||h<1||w>128||h>128)return false;
  let at=8,header=false,data=false,endedData=false,palette=false;
  while(at+12<=b.length){
   const size=view.getUint32(at);if(size>b.length-at-12)return false;
   const type=raw.slice(at+4,at+8),end=at+12+size;
   if(!/^[A-Za-z]{2}[A-Z][A-Za-z]$/.test(type))return false;
   let crc=0xffffffff;for(let i=at+4;i<at+8+size;i++){crc^=b[i];for(let bit=0;bit<8;bit++)crc=(crc>>>1)^((crc&1)?0xedb88320:0);}
   if(((crc^0xffffffff)>>>0)!==view.getUint32(at+8+size))return false;
   if(type==='IHDR'){if(header||at!==8||size!==13)return false;header=true;}
   else if(type==='IEND')return size===0&&data&&end===b.length;
   else if(type==='IDAT'){if(endedData)return false;data=true;}
   else {if(data)endedData=true;if(type==='PLTE'){if(palette||data||size===0||size>768||size%3!==0)return false;palette=true;}else if(type[0]===type[0].toUpperCase())return false;}
   at=end;
  }
 }catch{return false;}return false;
}
export function validEntryName(value:string){return value.length>=1&&value.length<=20&&!!value.trim()&&!/[\u0000-\u001f\u007f-\u009f]/.test(value);}
