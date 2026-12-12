// Derived from Zafiro.Avalonia.Mcp (https://github.com/SuperJMN/Zafiro.Avalonia.Mcp), MIT License,
// Copyright (c) 2026 José Manuel Nieto. Modified for YAAT.

namespace Yaat.Client.Automation.Protocol;

/// <summary>The method names a request's <c>method</c> field carries.</summary>
public static class ProtocolMethods
{
    public const string CallAppTool = "call_app_tool";
    public const string Click = "click";
    public const string ClickPoint = "click_point";
    public const string Drag = "drag";
    public const string Focus = "focus";
    public const string GetSimTime = "get_sim_time";
    public const string GetTree = "get_tree";
    public const string Hover = "hover";
    public const string ListAppTools = "list_app_tools";
    public const string ListWindows = "list_windows";
    public const string Ping = "ping";
    public const string QueueFilePick = "queue_file_pick";
    public const string Screenshot = "screenshot";
    public const string SelectItem = "select_item";
    public const string SendKeys = "send_keys";
    public const string SetText = "set_text";
    public const string WaitFor = "wait_for";
    public const string WaitUntil = "wait_until";
}
