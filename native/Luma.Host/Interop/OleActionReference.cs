using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
namespace Luma.Host.Interop;

public static class OleActionReference
{
 public const string FormatName="Luma.SavedActionReference.v1";
 private static readonly short Format=unchecked((short)RegisterClipboardFormat(FormatName));
 private static FORMATETC Descriptor=>new(){cfFormat=Format,dwAspect=DVASPECT.DVASPECT_CONTENT,lindex=-1,tymed=TYMED.TYMED_HGLOBAL};
 public static IDataObject Create(string token)=>new TokenData(token);
 public static string? Read(IDataObject data){STGMEDIUM medium=default;var obtained=false;try{var format=Descriptor;if(data.QueryGetData(ref format)!=0)return null;data.GetData(ref format,out medium);obtained=true;if(medium.tymed!=TYMED.TYMED_HGLOBAL||GlobalSize(medium.unionmember).ToUInt64()!=66)return null;var ptr=GlobalLock(medium.unionmember);if(ptr==IntPtr.Zero)return null;try{var token=Marshal.PtrToStringUni(ptr,32);return token is not null&&Guid.TryParseExact(token,"N",out _)?token:null;}finally{GlobalUnlock(medium.unionmember);}}catch{return null;}finally{if(obtained)ReleaseStgMedium(ref medium);}}
 public static void Run(IDataObject data,Func<bool> alive){var source=new Source(alive);Marshal.ThrowExceptionForHR(DoDragDrop(data,source,1,out _));GC.KeepAlive(source);}
 [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
 private sealed class TokenData(string token):IDataObject
 {
  public int QueryGetData(ref FORMATETC f)=>f.cfFormat==Format&&f.dwAspect==DVASPECT.DVASPECT_CONTENT&&f.lindex==-1&&(f.tymed&TYMED.TYMED_HGLOBAL)!=0?0:unchecked((int)0x80040064);
  public void GetData(ref FORMATETC f,out STGMEDIUM medium){Marshal.ThrowExceptionForHR(QueryGetData(ref f));var bytes=Encoding.Unicode.GetBytes(token+"\0");var handle=GlobalAlloc(2,(UIntPtr)bytes.Length);if(handle==IntPtr.Zero)throw new OutOfMemoryException();var ptr=GlobalLock(handle);if(ptr==IntPtr.Zero){GlobalFree(handle);throw new OutOfMemoryException();}try{Marshal.Copy(bytes,0,ptr,bytes.Length);}finally{GlobalUnlock(handle);}medium=new(){tymed=TYMED.TYMED_HGLOBAL,unionmember=handle,pUnkForRelease=null};}
  public void GetDataHere(ref FORMATETC f,ref STGMEDIUM m)=>throw new COMException("Unsupported",unchecked((int)0x80004001));
  public int GetCanonicalFormatEtc(ref FORMATETC f,out FORMATETC canonical){canonical=f;canonical.ptd=IntPtr.Zero;return 0x00040130;}
  public void SetData(ref FORMATETC f,ref STGMEDIUM m,bool release)=>throw new COMException("Read only",unchecked((int)0x80004001));
  public IEnumFORMATETC EnumFormatEtc(DATADIR direction)=>direction==DATADIR.DATADIR_GET?new Formats():throw new COMException("Read only",unchecked((int)0x80004001));
  public int DAdvise(ref FORMATETC f,ADVF flags,IAdviseSink sink,out int connection){connection=0;return unchecked((int)0x80040003);}
  public void DUnadvise(int connection)=>throw new COMException("Unsupported",unchecked((int)0x80040003));
  public int EnumDAdvise(out IEnumSTATDATA? advise){advise=null;return unchecked((int)0x80040003);}
 }
 [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
 private sealed class Formats:IEnumFORMATETC
 {
  private bool _read;
  public int Next(int count,FORMATETC[] formats,int[]? fetched){var take=count>0&&!_read?1:0;if(take==1){formats[0]=Descriptor;_read=true;}if(fetched is {Length:>0})fetched[0]=take;return take==count?0:1;}
  public int Skip(int count){if(count==0)return 0;var available=!_read;_read=true;return available&&count==1?0:1;}
  public int Reset(){_read=false;return 0;}
  public void Clone(out IEnumFORMATETC clone)=>clone=new Formats{_read=_read};
 }
 [ComVisible(true),Guid("00000121-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 public interface IDropSource{[PreserveSig]int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)]bool escape,uint keys);[PreserveSig]int GiveFeedback(uint effect);}
 [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
 private sealed class Source(Func<bool> alive):IDropSource{public int QueryContinueDrag(bool escape,uint keys)=>escape||!alive()?0x00040101:(keys&1)==0?0x00040100:0;public int GiveFeedback(uint effect)=>0x00040102;}
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern uint RegisterClipboardFormat(string format);
 [DllImport("kernel32.dll")]private static extern IntPtr GlobalAlloc(uint flags,UIntPtr size);
 [DllImport("kernel32.dll")]private static extern IntPtr GlobalFree(IntPtr memory);
 [DllImport("kernel32.dll")]private static extern IntPtr GlobalLock(IntPtr memory);
 [DllImport("kernel32.dll")]private static extern bool GlobalUnlock(IntPtr memory);
 [DllImport("kernel32.dll")]private static extern UIntPtr GlobalSize(IntPtr memory);
 [DllImport("ole32.dll")]private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
 [DllImport("ole32.dll")]private static extern int DoDragDrop([MarshalAs(UnmanagedType.Interface)]IDataObject data,[MarshalAs(UnmanagedType.Interface)]IDropSource source,uint allowed,out uint effect);
}
