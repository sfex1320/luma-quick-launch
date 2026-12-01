import {useEffect,useState} from 'react';
import type {Preferences} from '../contracts';
export function CollapseSettings({value,onChange}:{value:Preferences;onChange:(p:Preferences)=>void}){
 const [delay,setDelay]=useState(String(value.collapseDelayMs??750));
 useEffect(()=>setDelay(String(value.collapseDelayMs??750)),[value.collapseDelayMs]);
 const valid=/^\d+$/.test(delay)&&Number(delay)>=150&&Number(delay)<=10000;
 return <fieldset className="collapse-settings"><legend>独立收起规则</legend><div className="shortcut-config-grid">
 <label className="toggle-row"><span>鼠标移出后收起<small>回到工具栏或入口会重新计时</small></span><input aria-label="鼠标移出后收起" type="checkbox" checked={value.autoHide&&(value.edgeCollapseMode??'leave')==='leave'} onChange={e=>onChange({...value,autoHide:e.target.checked,...(e.target.checked?{edgeCollapseMode:'leave' as const}:{})})}/><i/></label>
 <label className="toggle-row"><span>点击外部收起<small>与延时独立，收起后已开始的动作继续执行</small></span><input aria-label="点击外部收起" type="checkbox" checked={value.collapseOnOutsideClick??true} onChange={e=>onChange({...value,collapseOnOutsideClick:e.target.checked})}/><i/></label>
 <label>收起延时（毫秒）<input aria-label="收起延时（毫秒）" type="number" min={150} max={10000} step={50} value={delay} onChange={e=>{const next=e.target.value;setDelay(next);if(/^\d+$/.test(next)&&Number(next)>=150&&Number(next)<=10000)onChange({...value,collapseDelayMs:Number(next)});}}/><small>150–10000 毫秒，默认 750 毫秒</small>{!valid&&<small role="alert">请输入 150–10000 的整数</small>}</label>
 </div></fieldset>;
}
