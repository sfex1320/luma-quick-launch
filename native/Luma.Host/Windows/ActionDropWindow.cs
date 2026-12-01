using System.Runtime.InteropServices;
using IDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Luma.Host.Interop;
using Luma.Host.Services;
namespace Luma.Host.Windows;

/// <summary>Small explicit OLE adding zone above the WebView child HWND, only during internal drag.</summary>
internal sealed class ActionDropWindow:Window,IDisposable
{
 private readonly ActionDragLease _lease;
 private OleDropRegistration? _registration;
 private IntPtr _handle;
 public void SetSavedName(string name){ToolTip=$"添加动作按钮：{name}";if(Content is Border {Child:TextBlock text}){text.Text=$"＋ 添加动作\n{name}";text.TextTrimming=TextTrimming.CharacterEllipsis;}}
 public ActionDropWindow(ActionDragLease lease,Func<OlePoint,bool> available){_lease=lease;Title="Luma Action Adding Zone";WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;ShowActivated=false;ShowInTaskbar=false;Topmost=true;Width=72;Height=64;Background=new SolidColorBrush(Color.FromRgb(226,248,235));Content=new Border{BorderBrush=new SolidColorBrush(Color.FromRgb(34,131,92)),BorderThickness=new Thickness(2),CornerRadius=new CornerRadius(8),Child=new TextBlock{Text="＋\n添加动作",TextAlignment=TextAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Foreground=new SolidColorBrush(Color.FromRgb(34,100,70)),FontSize=12}};SourceInitialized+=(_,_)=>{_handle=new WindowInteropHelper(this).Handle;Win32.SetWindowLong(_handle,Win32.GWL_EXSTYLE,Win32.GetWindowLong(_handle,Win32.GWL_EXSTYLE)|Win32.WS_EX_NOACTIVATE|Win32.WS_EX_TOOLWINDOW);_registration=new(_handle,new Target(_lease,available));};}
 public void Position(Rect rect){if(!IsVisible)Show();Win32.SetWindowPos(_handle,Win32.HwndTopmost,(int)rect.X,(int)rect.Y,Math.Max(1,(int)rect.Width),Math.Max(1,(int)rect.Height),Win32.SWP_NOACTIVATE);}
 public void Dispose(){_registration?.Dispose();_registration=null;Close();}
 [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
 public sealed class Target(ActionDragLease lease,Func<OlePoint,bool> available):IOleDropTarget
 {
  private string? _token;
  public int DragEnter(IDataObject data,uint keys,OlePoint point,ref uint effect){_token=OleActionReference.Read(data);effect=available(point)&&lease.Accepts(_token)?1u:0;return 0;}
  public int DragOver(uint keys,OlePoint point,ref uint effect){effect=available(point)&&lease.Accepts(_token)?1u:0;return 0;}
  public int DragLeave(){_token=null;return 0;}
  public int Drop(IDataObject data,uint keys,OlePoint point,ref uint effect){var token=OleActionReference.Read(data);effect=available(point)&&lease.Drop(token)?1u:0;_token=null;return 0;}
 }
}
