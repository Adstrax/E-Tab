using System;
using System.Runtime.InteropServices;
public static class MaskRecovery {
 const string Owner="ETabProbe.Owner";
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr p,IntPtr after,string name,string title);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetPropW(IntPtr h,string name);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr RemovePropW(IntPtr h,string name);
 [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr h,int index);
 [DllImport("user32.dll")] static extern int SetWindowLongW(IntPtr h,int index,int value);
 [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h,int key,byte alpha,int flags);
 [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h,int cmd);
 // Run only after the exact child exits. Never show a frame that was merely preloaded.
 public static int Release(int pid){
  int count=0;
  var h=IntPtr.Zero;
  for(int n=0;n<128;n++){
   h=FindWindowExW(IntPtr.Zero,h,"CabinetWClass",null);
   if(h==IntPtr.Zero)break;
   if(GetPropW(h,Owner).ToInt64()!=pid)continue;
   bool active=RemovePropW(h,"ETabProbe.Mask")!=IntPtr.Zero;
   SetLayeredWindowAttributes(h,0,255,2);
   SetWindowLongW(h,-20,GetWindowLongW(h,-20)&~0x80000);
   RemovePropW(h,Owner);
   if(active)ShowWindowAsync(h,4);
   count++;
  }
  return count;
 }
}
