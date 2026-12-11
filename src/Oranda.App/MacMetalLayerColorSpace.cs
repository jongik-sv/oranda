using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Oranda.App;

/// <summary>
/// 시험용(환경 변수 ORANDA_MAC_METAL_SRGB=1): macOS 창의 CAMetalLayer 에 sRGB 색 공간을 지정한다.
/// Avalonia 는 Metal 층에 색 공간을 지정하지 않아, macOS 가 내보낼 때마다 색 맞춤이 달라지며 창 전체 밝기가 출렁인다는 가설을 확인하는 데 쓴다
/// (사용자 제보 2026-12-11). Metal 로 그릴 때만 뜻이 있다(ORANDA_MAC_RENDERING=metal). 실패해도 조용히 넘어간다.
/// </summary>
internal static class MacMetalLayerColorSpace
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    /// <summary>환경 변수가 켜져 있고 macOS 면 모든 창이 열릴 때 Metal 층에 sRGB 를 지정한다.</summary>
    public static void InstallIfRequested()
    {
        if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("ORANDA_MAC_METAL_SRGB") is not "1")
        {
            return;
        }

        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            Apply(window);
            Dispatcher.UIThread.Post(() => Apply(window), DispatcherPriority.Background); // 렌더 대상이 늦게 붙는 경우
        }, RoutingStrategies.Direct);
    }

    private static void Apply(Window window)
    {
        try
        {
            if (window.TryGetPlatformHandle() is not { Handle: not 0 } handle)
            {
                return;
            }

            var tagged = Tag(Send(handle.Handle, "contentView"), Srgb());
            System.Diagnostics.Trace.WriteLine($"[render] metal sRGB tag: {tagged} layer(s) in {window.GetType().Name}");
        }
#pragma warning disable CA1031 // 시험 기능: 어떤 실패도 앱을 멈추지 않는다.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            System.Diagnostics.Trace.WriteLine($"[render] metal sRGB tag failed: {ex.GetType().Name}");
        }
    }

    /// <summary>뷰와 그 아래 뷰들의 층 중 CAMetalLayer 에 색 공간을 지정하고 지정한 수를 돌려준다.</summary>
    private static int Tag(IntPtr view, IntPtr colorSpace)
    {
        if (view == IntPtr.Zero || colorSpace == IntPtr.Zero)
        {
            return 0;
        }

        var count = 0;
        var layer = Send(view, "layer");
        if (layer != IntPtr.Zero && SendBool(layer, "isKindOfClass:", objc_getClass("CAMetalLayer")))
        {
            SendPtr(layer, "setColorspace:", colorSpace);
            count++;
        }

        var subviews = Send(view, "subviews");
        var n = subviews == IntPtr.Zero ? 0 : (long)SendNUInt(subviews, "count");
        for (long i = 0; i < n; i++)
        {
            count += Tag(SendIndex(subviews, "objectAtIndex:", (nuint)i), colorSpace);
        }

        return count;
    }

    private static IntPtr _srgb;

    private static IntPtr Srgb()
    {
        if (_srgb != IntPtr.Zero)
        {
            return _srgb;
        }

        var lib = NativeLibrary.Load(CoreGraphics);
        var name = Marshal.ReadIntPtr(NativeLibrary.GetExport(lib, "kCGColorSpaceSRGB"));
        _srgb = CGColorSpaceCreateWithName(name);
        return _srgb;
    }

    private static IntPtr Send(IntPtr target, string selector) => objc_msgSend(target, sel_registerName(selector));

    private static bool SendBool(IntPtr target, string selector, IntPtr arg) => objc_msgSend_bool(target, sel_registerName(selector), arg);

    private static void SendPtr(IntPtr target, string selector, IntPtr arg) => objc_msgSend_ptr(target, sel_registerName(selector), arg);

    private static nuint SendNUInt(IntPtr target, string selector) => objc_msgSend_nuint(target, sel_registerName(selector));

    private static IntPtr SendIndex(IntPtr target, string selector, nuint index) => objc_msgSend_index(target, sel_registerName(selector), index);

    [DllImport(ObjC, CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr objc_msgSend(IntPtr target, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool objc_msgSend_bool(IntPtr target, IntPtr selector, IntPtr arg);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void objc_msgSend_ptr(IntPtr target, IntPtr selector, IntPtr arg);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nuint objc_msgSend_nuint(IntPtr target, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr objc_msgSend_index(IntPtr target, IntPtr selector, nuint index);

    [DllImport(CoreGraphics)]
    private static extern IntPtr CGColorSpaceCreateWithName(IntPtr name);
}
