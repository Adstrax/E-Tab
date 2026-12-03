using System;
using ETab.Models;
using Microsoft.Win32;

namespace ETab.Managers;

internal enum InterfaceLanguage { System, English, SimplifiedChinese }
internal enum InterfaceTheme { System, Light, Dark }

/// <summary>
/// The few settings the conversion needs. Everything is kept in the same
/// registry key the rest of this app uses, and every read falls back to a
/// sensible default: a setting must never be able to stop the app starting.
/// </summary>
public static class SettingsManager
{
    private const string KeyPath = @"Software\E-Tab";
    private static InterfaceLanguage _language = ReadChoice<InterfaceLanguage>("InterfaceLanguage");
    private static InterfaceTheme _theme = ReadChoice<InterfaceTheme>("InterfaceTheme");

    internal static InterfaceLanguage Language
    {
        get => _language;
        set { _language = value; WriteInt("InterfaceLanguage", (int)value); }
    }

    internal static InterfaceTheme Theme
    {
        get => _theme;
        set { _theme = value; WriteInt("InterfaceTheme", (int)value); }
    }

    /// <summary>
    /// Whether a folder that is opened in a window of its own is moved into a
    /// tab of the window folders gather in. On by default: it is the whole point
    /// of the app.
    /// </summary>
    public static bool AutoMerge
    {
        get => ReadBool("AutoMerge", true);
        set => WriteBool("AutoMerge", value);
    }

    /// <summary>
    /// Whether E-Tab checks for a newer stable release in the background and
    /// downloads it after it has passed GitHub's integrity checks. On by
    /// default; installation still waits until the user restarts the app.
    /// </summary>
    public static bool AutoUpdate
    {
        get => ReadBool("AutoUpdate", true);
        set => WriteBool("AutoUpdate", value);
    }

    /// <summary>
    /// True when Windows itself is drawing window frames in a way that a hidden
    /// window cannot be made invisible without a visible flicker, in which case
    /// the window is moved out of the way instead.
    /// </summary>
    public static bool HaveThemeIssue
    {
        get => ReadBool("HaveThemeIssue", false);
        set => WriteBool("HaveThemeIssue", value);
    }

    /// <summary>Whether the folders that were open last time are opened again.</summary>
    public static bool RestorePreviousWindows
    {
        get => ReadBool("RestorePreviousWindows", false);
        set => WriteBool("RestorePreviousWindows", value);
    }

    /// <summary>Whether the windows that were closed are remembered.</summary>
    public static bool SaveClosedHistory
    {
        get => ReadBool("SaveClosedHistory", false);
        set => WriteBool("SaveClosedHistory", value);
    }

    /// <summary>
    /// The windows that were open when the app last went away, so a restart can
    /// bring them back. Only ever read when <see cref="RestorePreviousWindows"/>
    /// is on.
    /// </summary>
    public static WindowRecord[]? ClosedWindows { get; set; }

    private static T ReadChoice<T>(string name) where T : struct, Enum
    {
        var value = ReadInt(name);
        return value is int choice && Enum.IsDefined(typeof(T), choice)
            ? (T)Enum.ToObject(typeof(T), choice) : default;
    }

    private static bool ReadBool(string name, bool fallback) =>
        ReadInt(name) is int value ? value != 0 : fallback;

    private static int? ReadInt(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key?.GetValue(name) is int value ? value : null;
        }
        catch
        {
            return null;
        }
    }

    private static void WriteBool(string name, bool value) => WriteInt(name, value ? 1 : 0);

    private static void WriteInt(string name, int value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath, true);
            key?.SetValue(name, value, RegistryValueKind.DWord);
        }
        catch
        {
            // Settings persistence is best effort.
        }
    }
}
