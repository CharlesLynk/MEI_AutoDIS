using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace MbrohDrawingIndexCreator;

// Pop-ups that the user can move and resize (a ContentDialog can do neither): each is a window of its own, owned by the window it
// belongs to, and a modal one disables its owner until it closes.
public sealed partial class MainWindow
{
	private const int OwnerWindowIndex = -8;

	[DllImport("user32.dll")]
	private static extern bool EnableWindow(IntPtr window, bool enable);

	[DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
	private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

	private static IntPtr HandleOf(Window window) => WinRT.Interop.WindowNative.GetWindowHandle(window);

	// Shows `body` in a window titled `title` with an optional fixed `top` part above it (always visible) and a Close button plus an optional
	// primary button below. Completes with true when the primary button was pressed (onPrimary runs first), false otherwise.
	// closeWhenDeactivated: the window closes as soon as another window is clicked (a light pop-up).
	private Task<bool> ShowPopupWindowAsync(string title, UIElement? top, UIElement body, string? primaryText, string closeText, double width, double height, Window? owner = null, Action? onPrimary = null, bool closeWhenDeactivated = false, bool modal = true, Action<Window>? windowCreated = null, bool scrollBody = true)
	{
		Window ownerWindow = owner ?? this;
		TaskCompletionSource<bool> finished = new TaskCompletionSource<bool>();
		Window popup = new Window { Title = title };
		windowCreated?.Invoke(popup);
		bool primaryPressed = false;

		Grid root = new Grid
		{
			Padding = new Thickness(16),
			RowSpacing = 10.0,
			Background = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"]
		};
		root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
		root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		if (top != null)
		{
			Grid.SetRow((FrameworkElement)top, 0);
			root.Children.Add(top);
		}
		// scrollBody false: the body fills the window and scrolls its own parts.
		FrameworkElement middle = scrollBody
			? new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 16, 0) }
			: (FrameworkElement)body;
		Grid.SetRow(middle, 1);
		root.Children.Add(middle);
		StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8.0, HorizontalAlignment = HorizontalAlignment.Right };
		Button close = new Button { Content = closeText };
		close.Click += (object s, RoutedEventArgs a) => popup.Close();
		buttons.Children.Add(close);
		if (primaryText != null)
		{
			Button primary = new Button { Content = primaryText, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
			primary.Click += (object s, RoutedEventArgs a) =>
			{
				onPrimary?.Invoke();
				primaryPressed = true;
				popup.Close();
			};
			buttons.Children.Add(primary);
		}
		Grid.SetRow(buttons, 2);
		root.Children.Add(buttons);
		root.KeyDown += (object s, KeyRoutedEventArgs a) =>
		{
			if (a.Key == Windows.System.VirtualKey.Escape)
			{
				popup.Close();
			}
		};
		popup.Content = root;
		try
		{
			string icon = Path.Combine(GetPackageContentDirectory(), "Assets", "AppIcon.ico");
			if (File.Exists(icon))
			{
				popup.AppWindow.SetIcon(icon);
			}
		}
		catch (Exception)
		{
		}
		double scale = ownerWindow.Content?.XamlRoot?.RasterizationScale ?? 1.0;
		SizeInt32 size = new SizeInt32((int)(width * scale), (int)(height * scale));
		// Never larger than the screen the owner is on, and never partly off it.
		RectInt32? screen = null;
		try
		{
			screen = DisplayArea.GetFromWindowId(ownerWindow.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
			size = new SizeInt32(Math.Min(size.Width, screen.Value.Width), Math.Min(size.Height, screen.Value.Height));
		}
		catch (Exception)
		{
		}
		popup.AppWindow.Resize(size);
		try
		{
			PointInt32 ownerPosition = ownerWindow.AppWindow.Position;
			SizeInt32 ownerSize = ownerWindow.AppWindow.Size;
			int x = ownerPosition.X + (ownerSize.Width - size.Width) / 2;
			int y = ownerPosition.Y + (ownerSize.Height - size.Height) / 2;
			if (screen.HasValue)
			{
				x = Math.Clamp(x, screen.Value.X, screen.Value.X + screen.Value.Width - size.Width);
				y = Math.Clamp(y, screen.Value.Y, screen.Value.Y + screen.Value.Height - size.Height);
			}
			else
			{
				x = Math.Max(0, x);
				y = Math.Max(0, y);
			}
			popup.AppWindow.Move(new PointInt32(x, y));
		}
		catch (Exception)
		{
		}
		if (popup.AppWindow.Presenter is OverlappedPresenter presenter)
		{
			presenter.IsMinimizable = false;
		}
		IntPtr popupHandle = HandleOf(popup);
		IntPtr ownerHandle = HandleOf(ownerWindow);
		SetWindowLongPtr(popupHandle, OwnerWindowIndex, ownerHandle);
		if (modal)
		{
			EnableWindow(ownerHandle, false);
		}
		bool activated = false;
		if (closeWhenDeactivated)
		{
			popup.Activated += (object s, WindowActivatedEventArgs a) =>
			{
				if (a.WindowActivationState == WindowActivationState.Deactivated)
				{
					if (activated)
					{
						popup.Close();
					}
				}
				else
				{
					activated = true;
				}
			};
		}
		popup.Closed += (object s, WindowEventArgs a) =>
		{
			if (modal)
			{
				EnableWindow(ownerHandle, true);
			}
			ownerWindow.Activate();
			finished.TrySetResult(primaryPressed);
		};
		popup.Activate();
		return finished.Task;
	}
}
