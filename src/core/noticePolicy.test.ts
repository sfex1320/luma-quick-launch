import {describe,it,expect} from 'vitest';
import {openingNotice,shouldShowNotice} from './noticePolicy';

describe('notice policy',()=>{
 it('hides accepted and success information by default while keeping errors',()=>{
  expect(shouldShowNotice('success',undefined)).toBe(false);
  expect(shouldShowNotice('success',false)).toBe(false);
  expect(shouldShowNotice('success',true)).toBe(true);
  expect(shouldShowNotice('error',false)).toBe(true);
 });
 it('reports only verified opening results as completed openings',()=>{
  expect(openingNotice('文件夹',{accepted:true,openingResult:'newTab',verified:true})).toBe('已在新标签页打开「文件夹」');
  expect(openingNotice('文件夹',{accepted:true,openingResult:'newWindow',verified:false})).toBe('已请求打开「文件夹」');
  expect(openingNotice('文件夹',{accepted:true,openingResult:null})).toBe('已请求打开「文件夹」');
 });
});
