namespace Luma.Host.Services;

internal sealed class ExplorerInputContinuity(uint? tick,(int X,int Y)? pointer)
{
    private uint? _tick=tick;
    private (int X,int Y)? _pointer=pointer;
    private bool _cancelled;
    // Explicit opening has its own input rule. Pointer movement can advance the
    // input tick; pressed input or a new tick at the same point cancels. Update
    // after each finite sample so an earlier move cannot mask later typing.
    public bool Allows(uint? current,(int X,int Y)? position,bool pressed)
    {
        if(_cancelled)return false;
        if(!_tick.HasValue || !_pointer.HasValue || !current.HasValue || !position.HasValue || pressed || current!=_tick && position==_pointer)
        { _cancelled=true;return false; }
        _tick=current;_pointer=position;return true;
    }
}
