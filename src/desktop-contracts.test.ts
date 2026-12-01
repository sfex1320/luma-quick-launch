import { describe, expect, it, vi, afterEach } from 'vitest';
import * as contracts from './contracts';
const {resultSchemas} = contracts;
const result = { completed: true, changedCount: 2, verifiedCount: 2, message: '已核验' };
const status = {available:true,message:'读取',autoArrange:false,revision:0,restoreTime:null,entries:[{id:'a',name:'A',category:'design',system:false,detectedCategory:'apps',overridden:true}],lastResult:result,saveAccepted:false};
describe('desktop protocol',()=>{
 it('validates all desktop endpoints without changing state protocol',()=>{
  for(const method of ['desktop.getStatus','desktop.saveCategories','desktop.saveOptions']) expect((resultSchemas as any)[method]?.safeParse(status)?.success).toBe(true);
  for(const method of ['desktop.organize','desktop.restore']) expect((resultSchemas as any)[method]?.safeParse(result)?.success).toBe(true);
 });
 it('accepts smart categories and group provenance while bounding total categories',()=>{
  const schema=resultSchemas['desktop.getStatus'];
  const smart={...status,categoryCount:12,groups:[{id:'office',name:'办公软件',count:1}],entries:[{...status.entries[0],category:'office',detectedCategory:'office',groupId:'office'}]};
  expect(schema.safeParse(smart).success).toBe(true);
  for(const categoryCount of [0,13,1.5])expect(schema.safeParse({...smart,categoryCount}).success).toBe(false);
  const legacy=schema.parse(status) as any;
  expect(legacy.categoryCount).toBe(6);expect(legacy.groups).toEqual([]);expect(legacy.entries[0].groupId).toBe('');
 });
 it('rejects unbounded, invalid and extra native outcome fields',()=>{
  const schema=(resultSchemas as any)['desktop.organize'];
  for(const invalid of [{...result,changedCount:-1},{...result,verifiedCount:4097},{...result,changedCount:1.5},{...result,unexpected:true}]) expect(schema?.safeParse(invalid)?.success).toBe(false);
 });
 it('requires classification provenance and durable save acknowledgement',()=>{
  const schema=(resultSchemas as any)['desktop.getStatus'];
  for(const invalid of [{...status,saveAccepted:undefined},{...status,entries:[{...status.entries[0],detectedCategory:'unknown'}]},{...status,revision:2147483648}]) expect(schema?.safeParse(invalid)?.success).toBe(false);
 });
});
describe('industry desktop contracts',()=>{
 it('defaults old status to fixed mode, original screen and no catalog claim',()=>{
  const parsed=resultSchemas['desktop.getStatus'].parse(status);
  expect(parsed).toMatchObject({selectionMode:'fixed',allowCrossScreen:false,catalogVersion:'',catalogProductCount:0,catalogBytes:0,populationCoverageVerified:false});
  expect(parsed.entries[0]).toMatchObject({softwareId:null,purposeId:'',purposeName:'',industryId:null,recognitionSource:''});
 });
 it('accepts more than twelve nonempty automatic groups up to the desktop bound',()=>{
  const groups=Array.from({length:4096},(_,i)=>({id:`purpose-${i}`,name:`用途${i}`,count:1}));
  const schema=resultSchemas['desktop.getStatus'];
  expect(schema.safeParse({...status,selectionMode:'automatic',groups}).success).toBe(true);
  expect(schema.safeParse({...status,selectionMode:'automatic',groups:[...groups,{id:'extra',name:'溢出',count:1}]}).success).toBe(false);
  expect(schema.safeParse({...status,groups:[{id:'empty',name:'空组',count:0}]}).success).toBe(false);
 });
 it('strictly validates mode, catalog and recognition hints without making them required for old entries',()=>{
  const schema=resultSchemas['desktop.getStatus'];
  const current={...status,selectionMode:'automatic',allowCrossScreen:true,catalogVersion:'2026.10',catalogProductCount:601,catalogBytes:700000,populationCoverageVerified:false,entries:[{...status.entries[0],softwareId:'adobe.photoshop',purposeId:'image-editing',purposeName:'图像编辑',industryId:'design',recognitionSource:'executable'}]};
  expect(schema.safeParse(current).success).toBe(true);
  for(const changes of [{selectionMode:'auto'},{allowCrossScreen:1},{catalogVersion:'a'.repeat(65)},{catalogProductCount:-1},{catalogProductCount:1.5},{catalogBytes:1048577},{populationCoverageVerified:true},{extra:true}])expect(schema.safeParse({...current,...changes}).success).toBe(false);
  for(const changes of [{softwareId:'非法 ID'},{purposeId:'bad id'},{industryId:'非法'},{purposeName:'a'.repeat(257)},{recognitionSource:'a'.repeat(257)},{extra:true}])expect(schema.safeParse({...current,entries:[{...current.entries[0],...changes}]}).success).toBe(false);
 });
 it('accepts only the legacy two option fields or all four option fields',()=>{
  const schema=contracts.DesktopSaveOptionsSchema;
  expect(schema.safeParse({expectedRevision:0,categoryCount:6}).success).toBe(true);
  expect(schema.safeParse({expectedRevision:2,categoryCount:12,selectionMode:'automatic',allowCrossScreen:true}).success).toBe(true);
  for(const invalid of [{expectedRevision:0,categoryCount:6,selectionMode:'automatic'},{expectedRevision:0,categoryCount:6,allowCrossScreen:false},{expectedRevision:0,categoryCount:6,selectionMode:'unknown',allowCrossScreen:true},{expectedRevision:0,categoryCount:13},{expectedRevision:-1,categoryCount:6},{expectedRevision:0,categoryCount:6,extra:true}])expect(schema.safeParse(invalid).success).toBe(false);
 });
});
afterEach(()=>{vi.unstubAllGlobals();vi.resetModules();vi.useRealTimers();});
it('browser preview rejects all desktop operations instead of inventing an inventory',async()=>{
 vi.stubGlobal('window',{});vi.stubGlobal('location',{search:''});
 const {request}=await import('./bridge');
 for(const method of ['desktop.getStatus','desktop.organize','desktop.restore','desktop.saveCategories','desktop.saveOptions']) await expect(request(method as any,{})).rejects.toThrow('桌面');
});
it('retains mutation response beyond normal timeout',async()=>{
 vi.useFakeTimers();let receive:any;let sent:any;
 vi.stubGlobal('window',{chrome:{webview:{addEventListener:(_:any,fn:any)=>receive=fn,postMessage:(req:any)=>sent=req}}});vi.stubGlobal('location',{search:''});
 const {request}=await import('./bridge');
 for(const method of ['desktop.organize','desktop.restore','desktop.saveCategories','desktop.saveOptions']){
  const pending=request(method as any,{});let settled=false;pending.then(()=>settled=true,()=>settled=true);
  await vi.advanceTimersByTimeAsync(9000);expect(settled).toBe(false);
  receive({data:{protocol:1,type:'response',id:sent.id,ok:true,result:method.startsWith('desktop.save')?status:result}});await expect(pending).resolves.toBeDefined();
 }
});
