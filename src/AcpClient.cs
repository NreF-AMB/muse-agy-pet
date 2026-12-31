using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace MusePet
{
    internal class AcpPermissionOption
    {
        public string OptionId;
        public string Name;
        public string Kind;
    }

    internal class AcpPermissionRequest
    {
        public object RequestId;
        public string ToolName;
        public string Title;
        public string Detail;
        public string AllowOptionId;
        public string DenyOptionId;
    }

    // Lightweight persistent stdio NDJSON JSON-RPC 2.0 client for `agy.exe acp --stdio` (zero external DLLs!)
    internal class AcpClient : IDisposable
    {
        private Process _proc;
        private Thread _readThread;
        private readonly object _writeLock = new object();
        private readonly object _pendingLock = new object();
        private int _nextId = 1;
        private Dictionary<string, ManualResetEvent> _waitEvents = new Dictionary<string, ManualResetEvent>();
        private Dictionary<string, Dictionary<string, object>> _waitResults = new Dictionary<string, Dictionary<string, object>>();
        private volatile bool _disposed = false;
        private volatile bool _initialized = false;
        private string _activeSessionId = null;
        private string _appliedModel = null;
        private string _appliedEffort = null;
        private string _currentCwd = null;
        private readonly JavaScriptSerializer _ser = new JavaScriptSerializer();

        public Action<string> OnTextChunk;
        public Action<string, string, string, string> OnToolCall; // id, name, title, status
        public Action<AcpPermissionRequest> OnPermissionRequest;

        public string ActiveSessionId { get { return _activeSessionId; } }

        public bool IsAlive
        {
            get
            {
                try { return !_disposed && _proc != null && !_proc.HasExited && _initialized; }
                catch { return false; }
            }
        }

        private string GetSafeCwd()
        {
            if (!string.IsNullOrEmpty(_currentCwd) && Directory.Exists(_currentCwd)) return _currentCwd;
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home) && Directory.Exists(home)) return home;
            return PetConfig.GetBaseDir();
        }

        public bool EnsureStarted(string agyExe, out string error)
        {
            error = null;
            if (IsAlive) return true;
            StopProcess();

            if (string.IsNullOrEmpty(agyExe) || !File.Exists(agyExe))
            {
                error = "未找到 agy.exe（%LOCALAPPDATA%\\agy\\bin\\agy.exe）";
                return false;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(agyExe, "acp --stdio");
                psi.UseShellExecute = false;
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;

                _proc = Process.Start(psi);
                _proc.BeginErrorReadLine(); // drain stderr so pipe never deadlocks
                _initialized = false;

                _readThread = new Thread(ReadLoop);
                _readThread.IsBackground = true;
                _readThread.Start();

                Dictionary<string, object> initParams = new Dictionary<string, object>();
                initParams["protocolVersion"] = 1;
                Dictionary<string, object> caps = new Dictionary<string, object>();
                Dictionary<string, object> fs = new Dictionary<string, object>();
                fs["readTextFile"] = false;
                fs["writeTextFile"] = false;
                caps["fs"] = fs;
                caps["terminal"] = false;
                initParams["clientCapabilities"] = caps;
                Dictionary<string, object> info = new Dictionary<string, object>();
                info["name"] = "MusePet";
                info["version"] = "1.1.0";
                initParams["clientInfo"] = info;

                Dictionary<string, object> resp = CallRpc("initialize", initParams, 20000);
                if (resp == null || resp.ContainsKey("error"))
                {
                    error = ExtractRpcError(resp, "ACP 初始化超时");
                    StopProcess();
                    return false;
                }
                _initialized = true;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                StopProcess();
                return false;
            }
        }

        public bool EnsureSession(string desiredSessionId, out string sessionId, out string error)
        {
            error = null;
            sessionId = _activeSessionId;

            if (!string.IsNullOrEmpty(desiredSessionId) && string.Equals(_activeSessionId, desiredSessionId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Try loading an existing session first if requested
            if (!string.IsNullOrEmpty(desiredSessionId))
            {
                Dictionary<string, object> loadParams = new Dictionary<string, object>();
                loadParams["sessionId"] = desiredSessionId;
                loadParams["cwd"] = GetSafeCwd();
                loadParams["mcpServers"] = new object[0];
                Dictionary<string, object> loadResp = CallRpc("session/load", loadParams, 15000);
                if (loadResp != null && !loadResp.ContainsKey("error"))
                {
                    _activeSessionId = desiredSessionId;
                    _appliedModel = null;
                    _appliedEffort = null;
                    sessionId = _activeSessionId;
                    return true;
                }
            }

            Dictionary<string, object> newParams = new Dictionary<string, object>();
            newParams["cwd"] = GetSafeCwd();
            newParams["mcpServers"] = new object[0];
            Dictionary<string, object> resp = CallRpc("session/new", newParams, 20000);
            if (resp == null || resp.ContainsKey("error"))
            {
                error = ExtractRpcError(resp, "创建 ACP 会话失败");
                return false;
            }

            Dictionary<string, object> result = resp.ContainsKey("result") ? (resp["result"] as Dictionary<string, object>) : null;
            if (result != null && result.ContainsKey("sessionId") && result["sessionId"] != null)
            {
                _activeSessionId = result["sessionId"].ToString();
                _appliedModel = null;
                _appliedEffort = null;
                sessionId = _activeSessionId;
                return true;
            }
            error = "ACP 未返回 sessionId";
            return false;
        }

        public void ResetSession()
        {
            _activeSessionId = null;
            _appliedModel = null;
            _appliedEffort = null;
        }

        public void ApplyConfigIfNeeded(string model, string effort)
        {
            if (string.IsNullOrEmpty(_activeSessionId) || !IsAlive) return;
            if (!string.IsNullOrEmpty(model) && !string.Equals(model, "auto", StringComparison.OrdinalIgnoreCase) && model != _appliedModel)
            {
                Dictionary<string, object> p = new Dictionary<string, object>();
                p["sessionId"] = _activeSessionId;
                p["configId"] = "model";
                p["value"] = model;
                Dictionary<string, object> r = CallRpc("session/set_config_option", p, 8000);
                if (r != null && !r.ContainsKey("error")) _appliedModel = model;
            }
            if (!string.IsNullOrEmpty(effort) && effort != _appliedEffort)
            {
                Dictionary<string, object> p = new Dictionary<string, object>();
                p["sessionId"] = _activeSessionId;
                p["configId"] = "thought_level";
                p["value"] = effort;
                Dictionary<string, object> r = CallRpc("session/set_config_option", p, 8000);
                if (r != null && !r.ContainsKey("error")) _appliedEffort = effort;
            }
        }

        public bool SendPrompt(string text, out string stopReason, out string error)
        {
            stopReason = "";
            error = null;
            if (string.IsNullOrEmpty(_activeSessionId) || !IsAlive)
            {
                error = "ACP 会话未就绪";
                return false;
            }

            Dictionary<string, object> p = new Dictionary<string, object>();
            p["sessionId"] = _activeSessionId;
            Dictionary<string, object> part = new Dictionary<string, object>();
            part["type"] = "text";
            part["text"] = text;
            p["prompt"] = new object[] { part };

            // Long timeout (5 min) since user might pause to click Allow/Deny or run deep reasoning
            Dictionary<string, object> resp = CallRpc("session/prompt", p, 300000);
            if (resp == null)
            {
                error = "ACP 连接已断开或响应超时";
                return false;
            }
            if (resp.ContainsKey("error"))
            {
                error = ExtractRpcError(resp, "ACP 调用失败");
                return false;
            }
            Dictionary<string, object> res = resp.ContainsKey("result") ? (resp["result"] as Dictionary<string, object>) : null;
            if (res != null && res.ContainsKey("stopReason") && res["stopReason"] != null)
            {
                stopReason = res["stopReason"].ToString();
            }
            return true;
        }

        public void CancelActiveTurn()
        {
            if (string.IsNullOrEmpty(_activeSessionId) || !IsAlive) return;
            try
            {
                Dictionary<string, object> msg = new Dictionary<string, object>();
                msg["jsonrpc"] = "2.0";
                msg["method"] = "session/cancel";
                Dictionary<string, object> p = new Dictionary<string, object>();
                p["sessionId"] = _activeSessionId;
                msg["params"] = p;
                WriteRaw(msg);
            }
            catch { }
        }

        public void RespondPermission(object requestId, string optionId)
        {
            if (requestId == null || !IsAlive) return;
            try
            {
                Dictionary<string, object> msg = new Dictionary<string, object>();
                msg["jsonrpc"] = "2.0";
                msg["id"] = requestId;
                Dictionary<string, object> result = new Dictionary<string, object>();
                Dictionary<string, object> outcome = new Dictionary<string, object>();
                if (!string.IsNullOrEmpty(optionId))
                {
                    outcome["outcome"] = "selected";
                    outcome["optionId"] = optionId;
                }
                else
                {
                    outcome["outcome"] = "cancelled";
                }
                result["outcome"] = outcome;
                msg["result"] = result;
                WriteRaw(msg);
            }
            catch { }
        }

        private Dictionary<string, object> CallRpc(string method, Dictionary<string, object> paramObj, int timeoutMs)
        {
            int id = Interlocked.Increment(ref _nextId);
            string idKey = id.ToString();
            ManualResetEvent ev = new ManualResetEvent(false);
            lock (_pendingLock)
            {
                _waitEvents[idKey] = ev;
            }

            Dictionary<string, object> msg = new Dictionary<string, object>();
            msg["jsonrpc"] = "2.0";
            msg["id"] = id;
            msg["method"] = method;
            msg["params"] = paramObj ?? new Dictionary<string, object>();

            if (!WriteRaw(msg))
            {
                lock (_pendingLock) { _waitEvents.Remove(idKey); }
                ev.Dispose();
                return null;
            }

            Dictionary<string, object> response = null;
            try
            {
                if (ev.WaitOne(timeoutMs))
                {
                    lock (_pendingLock)
                    {
                        _waitResults.TryGetValue(idKey, out response);
                        _waitResults.Remove(idKey);
                    }
                }
            }
            finally
            {
                lock (_pendingLock) { _waitEvents.Remove(idKey); }
                ev.Dispose();
            }
            return response;
        }

        private bool WriteRaw(Dictionary<string, object> msg)
        {
            lock (_writeLock)
            {
                try
                {
                    if (_proc == null || _proc.HasExited) return false;
                    string json;
                    lock (_ser) { json = _ser.Serialize(msg); }
                    byte[] bytes = Encoding.UTF8.GetBytes(json + "\n");
                    _proc.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                    _proc.StandardInput.BaseStream.Flush();
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        private void ReadLoop()
        {
            try
            {
                Process proc = _proc;
                while (!_disposed && proc != null && !proc.HasExited)
                {
                    string line = proc.StandardOutput.ReadLine();
                    if (line == null) break;
                    line = line.Trim();
                    if (line.Length == 0 || !line.StartsWith("{")) continue;

                    Dictionary<string, object> obj = null;
                    try
                    {
                        JavaScriptSerializer localSer = new JavaScriptSerializer();
                        localSer.MaxJsonLength = 16 * 1024 * 1024;
                        obj = localSer.Deserialize<Dictionary<string, object>>(line);
                    }
                    catch
                    {
                        continue;
                    }
                    if (obj == null) continue;

                    bool hasMethod = obj.ContainsKey("method") && obj["method"] != null;
                    bool hasId = obj.ContainsKey("id") && obj["id"] != null;

                    if (hasMethod && hasId)
                    {
                        // Server-to-client request (e.g. session/request_permission)
                        HandleServerRequest(obj);
                    }
                    else if (hasMethod)
                    {
                        // Notification (e.g. session/update)
                        HandleNotification(obj);
                    }
                    else if (hasId)
                    {
                        // Response to client RPC
                        string idKey = obj["id"].ToString();
                        ManualResetEvent ev = null;
                        lock (_pendingLock)
                        {
                            if (_waitEvents.TryGetValue(idKey, out ev))
                            {
                                _waitResults[idKey] = obj;
                            }
                        }
                        if (ev != null)
                        {
                            try { ev.Set(); } catch { }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                // Wake any blocked RPC callers cleanly
                lock (_pendingLock)
                {
                    foreach (ManualResetEvent ev in _waitEvents.Values)
                    {
                        try { ev.Set(); } catch { }
                    }
                }
            }
        }

        private void HandleNotification(Dictionary<string, object> obj)
        {
            string method = obj["method"].ToString();
            if (method != "session/update") return;
            Dictionary<string, object> paramObj = obj.ContainsKey("params") ? (obj["params"] as Dictionary<string, object>) : null;
            if (paramObj == null) return;
            Dictionary<string, object> upd = paramObj.ContainsKey("update") ? (paramObj["update"] as Dictionary<string, object>) : null;
            if (upd == null || !upd.ContainsKey("sessionUpdate") || upd["sessionUpdate"] == null) return;

            string kind = upd["sessionUpdate"].ToString();
            if (kind == "agent_message_chunk")
            {
                Dictionary<string, object> content = upd.ContainsKey("content") ? (upd["content"] as Dictionary<string, object>) : null;
                if (content != null && content.ContainsKey("text") && content["text"] != null)
                {
                    string delta = content["text"].ToString();
                    if (!string.IsNullOrEmpty(delta) && OnTextChunk != null)
                    {
                        OnTextChunk(delta);
                    }
                }
            }
            else if (kind == "tool_call" || kind == "tool_call_update")
            {
                string tcId = GetStr(upd, "toolCallId");
                string name = GetStr(upd, "name");
                string title = GetStr(upd, "title");
                string status = GetStr(upd, "status");
                if (OnToolCall != null && !string.IsNullOrEmpty(name))
                {
                    OnToolCall(tcId, name, title, status);
                }
            }
        }

        private void HandleServerRequest(Dictionary<string, object> obj)
        {
            string method = obj["method"].ToString();
            object reqId = obj["id"];
            if (method == "session/request_permission")
            {
                Dictionary<string, object> p = obj.ContainsKey("params") ? (obj["params"] as Dictionary<string, object>) : null;
                AcpPermissionRequest req = new AcpPermissionRequest();
                req.RequestId = reqId;
                req.ToolName = "工具调用";
                req.Title = "";
                req.Detail = "";
                req.AllowOptionId = "allow";
                req.DenyOptionId = "deny";

                if (p != null)
                {
                    Dictionary<string, object> tc = p.ContainsKey("toolCall") ? (p["toolCall"] as Dictionary<string, object>) : null;
                    if (tc != null)
                    {
                        string nm = GetStr(tc, "name");
                        string tl = GetStr(tc, "title");
                        if (!string.IsNullOrEmpty(nm)) req.ToolName = nm;
                        if (!string.IsNullOrEmpty(tl)) req.Title = tl;
                        req.Detail = BuildToolDetail(tc);
                    }
                    ArrayList opts = p.ContainsKey("options") ? (p["options"] as ArrayList) : null;
                    if (opts != null)
                    {
                        string foundAllow = null;
                        string foundDeny = null;
                        for (int i = 0; i < opts.Count; i++)
                        {
                            Dictionary<string, object> o = opts[i] as Dictionary<string, object>;
                            if (o == null) continue;
                            string oid = GetStr(o, "optionId");
                            string okind = GetStr(o, "kind");
                            if (foundAllow == null && okind.IndexOf("allow", StringComparison.OrdinalIgnoreCase) >= 0)
                                foundAllow = oid;
                            if (foundDeny == null && okind.IndexOf("reject", StringComparison.OrdinalIgnoreCase) >= 0)
                                foundDeny = oid;
                        }
                        if (!string.IsNullOrEmpty(foundAllow)) req.AllowOptionId = foundAllow;
                        if (!string.IsNullOrEmpty(foundDeny)) req.DenyOptionId = foundDeny;
                    }
                }

                if (OnPermissionRequest != null)
                {
                    OnPermissionRequest(req);
                }
                else
                {
                    RespondPermission(reqId, req.DenyOptionId);
                }
            }
            else
            {
                // Respond cleanly to unsupported server requests
                Dictionary<string, object> err = new Dictionary<string, object>();
                err["jsonrpc"] = "2.0";
                err["id"] = reqId;
                Dictionary<string, object> eObj = new Dictionary<string, object>();
                eObj["code"] = -32601;
                eObj["message"] = "Method not supported by MusePet";
                err["error"] = eObj;
                WriteRaw(err);
            }
        }

        private static string BuildToolDetail(Dictionary<string, object> tc)
        {
            Dictionary<string, object> args = tc.ContainsKey("rawInput") ? (tc["rawInput"] as Dictionary<string, object>) : null;
            if (args == null) args = tc.ContainsKey("args") ? (tc["args"] as Dictionary<string, object>) : null;
            if (args != null)
            {
                if (args.ContainsKey("CommandLine") && args["CommandLine"] != null) return args["CommandLine"].ToString();
                if (args.ContainsKey("Path") && args["Path"] != null) return args["Path"].ToString();
                if (args.ContainsKey("Query") && args["Query"] != null) return args["Query"].ToString();
                if (args.ContainsKey("query") && args["query"] != null) return args["query"].ToString();
            }
            return GetStr(tc, "title");
        }

        private static string GetStr(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return "";
            return dict[key].ToString();
        }

        private static string ExtractRpcError(Dictionary<string, object> resp, string fallback)
        {
            if (resp != null && resp.ContainsKey("error"))
            {
                Dictionary<string, object> errObj = resp["error"] as Dictionary<string, object>;
                if (errObj != null && errObj.ContainsKey("message") && errObj["message"] != null)
                {
                    return errObj["message"].ToString();
                }
            }
            return fallback;
        }

        private void StopProcess()
        {
            _initialized = false;
            _activeSessionId = null;
            _appliedModel = null;
            _appliedEffort = null;
            Process p = _proc;
            _proc = null;
            if (p != null)
            {
                try { if (!p.HasExited) p.Kill(); } catch { }
                try { p.Dispose(); } catch { }
            }
            lock (_pendingLock)
            {
                foreach (ManualResetEvent ev in _waitEvents.Values)
                {
                    try { ev.Set(); } catch { }
                }
            }
        }

        public void Dispose()
        {
            _disposed = true;
            StopProcess();
        }
    }
}
