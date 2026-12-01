import {test,expect} from '@playwright/test';
import {nativeFixture,fixtureState} from './action-fixture';

test('summary follows graph connections rather than creation order',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=actions&mode=native');
 // Navigation can finish while React is still loading the saved-action view.
 await expect(page.getByRole('button',{name:'编辑动作 设计工作区',exact:true})).toBeVisible();
 await page.evaluate(()=>{const h=window as any;h.__emit('action.changed',{runId:'ordered',actionId:'flow',name:'Workflow',status:'completed',serial:10,
 nodes:['s','e','app','delay'].map(nodeId=>({nodeId,status:'completed',message:'fixture',verified:nodeId==='s'})),startedAt:'2026-10-03T05:00:00Z',finishedAt:'2026-10-03T05:00:01Z'});});
 await expect(page.getByLabel('动作运行结果').locator('li>strong')).toHaveText(['开始','设计软件','等待','完成']);
});

test('pinned actions occupy their own dock section while projects remain separate',async({page})=>{
 await nativeFixture(page);await page.goto('/?view=dock&mode=native');
 const group=page.getByRole('group',{name:'动作区',exact:true});
 await expect(group.getByRole('button',{name:'运行动作 设计工作区',exact:true})).toBeVisible();
 await expect(group.locator('.dock-slot')).toHaveCount(1);
 await expect(group.getByText(fixtureState.projects[0].name,{exact:true})).toHaveCount(0);
 await expect(page.getByRole('separator',{name:'动作分隔线'})).toBeVisible();
 await group.getByRole('button',{name:'运行动作 设计工作区',exact:true}).click();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='action.run').map((r:any)=>r.params))).toEqual([{id:'flow'}]);
});
