using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class Dlg {
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc p, IntPtr l);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
  [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
  [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr h, int id);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, string l);
  [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
  static string Class(IntPtr h) { var c = new StringBuilder(200); GetClassName(h, c, 200); return c.ToString(); }
  static string Title(IntPtr h) { var c = new StringBuilder(300); GetWindowText(h, c, 300); return c.ToString(); }
  // Dialogs (class #32770) owned by the given window.
  public static List<IntPtr> OwnedBy(IntPtr owner) { var r = new List<IntPtr>(); EnumWindows((h, l) => { if (IsWindowVisible(h) && Class(h) == "#32770" && GetWindow(h, 4) == owner) r.Add(h); return true; }, IntPtr.Zero); return r; }
  public static string Describe(IntPtr h) { return h.ToInt64() + " '" + Title(h) + "'"; }
  public static void Cancel(IntPtr dialog) { PostMessage(dialog, 0x0111, (IntPtr)2, IntPtr.Zero); }
  // Types the path into the file name box and presses the default button (Open or Save).
  public static string Accept(IntPtr dialog, string path) {
    IntPtr edit = IntPtr.Zero;
    EnumChildWindows(dialog, (h, l) => { if (Class(h) == "Edit" && GetDlgCtrlID(h) == 1148 || (Class(h) == "Edit" && edit == IntPtr.Zero && GetDlgCtrlID(GetWindow(h, 4)) == 1148)) edit = h; return true; }, IntPtr.Zero);
    if (edit == IntPtr.Zero) { EnumChildWindows(dialog, (h, l) => { if (Class(h) == "Edit" && IsWindowVisible(h)) edit = h; return true; }, IntPtr.Zero); }
    if (edit == IntPtr.Zero) return "no edit";
    SendMessage(edit, 0x000C, IntPtr.Zero, path);
    IntPtr ok = GetDlgItem(dialog, 1);
    PostMessage(dialog, 0x0111, (IntPtr)1, ok);
    return "typed into " + edit.ToInt64() + ", pressed " + ok.ToInt64() + " '" + Title(ok) + "'";
  }
}