export type NoticeKind = 'success'|'error';

export function shouldShowNotice(kind:NoticeKind,showSuccessNotices:boolean|undefined){return kind==='error'||showSuccessNotices===true;}

export function openingNotice(name:string,result:{accepted:boolean;openingResult?:'reused'|'newWindow'|'newTab'|null;verified?:boolean}){
 if(result.verified&&result.openingResult==='reused')return `已切换到「${name}」`;
 if(result.verified&&result.openingResult==='newWindow')return `已在新窗口打开「${name}」`;
 if(result.verified&&result.openingResult==='newTab')return `已在新标签页打开「${name}」`;
 return `已请求打开「${name}」`;
}
