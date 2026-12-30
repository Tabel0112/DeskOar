using System;
using System.Collections.Generic;
using System.Threading;

namespace DeskOar
{
    internal static class SearchPolicy
    {
        // Exact accessible names only. A substring like "search" can also describe
        // destructive operations, e.g. "Delete search history".
        static readonly HashSet<string> Buttons = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Search", "Find", "Submit search",
            "搜索", "搜索一下", "搜一下", "查找", "开始搜索"
        };
        static readonly HashSet<string> Fields = new HashSet<string>(Buttons,StringComparer.OrdinalIgnoreCase) {
            "Search box", "Search field", "Search query", "Search keywords", "Search term",
            "Enter keywords", "Enter search term", "Search by keyword",
            "搜索框", "搜索关键词", "请输入关键词", "请输入关键字", "请输入搜索关键词",
            "请输入搜索内容", "搜索内容", "查找内容"
        };

        internal static bool Button(string name) => name!=null && Buttons.Contains(name.Trim());
        internal static bool Field(string name) => name!=null && Fields.Contains(name.Trim());

        internal static bool CanReplace(string previous)
        {
            if (string.IsNullOrWhiteSpace(previous) || Uri.TryCreate(previous,UriKind.Absolute,out _)) return false;
            int count=0;
            for (int i=0; i<previous.Length; i++) {
                if (++count>256 || char.IsControl(previous[i]) || previous[i]=='\u2028' || previous[i]=='\u2029')
                    return false;
                if (char.IsSurrogatePair(previous,i)) i++;
                else if (char.IsSurrogate(previous[i])) return false;
            }
            return true;
        }

        // prepare(expectedValue, submit) must re-read the live pair and return
        // a single operation. Enter requires explicit selection. Never retry or roll back edits.
        internal static bool Run(string initial, string query, Func<string,bool,Action> prepare, CancellationToken cancel,
            string expectedPrevious=null)
        {
            cancel.ThrowIfCancellationRequested();
            if (expectedPrevious!=null && (initial!=expectedPrevious || !CanReplace(expectedPrevious)))
                throw new DeskError("FIELD_CHANGED","The previous search must exactly match the inspected field. Inspect again.");
            if (expectedPrevious==null && initial!="" && initial!=query)
                throw new DeskError("FIELD_NOT_EMPTY","Search would replace existing text. Inspect the field first.");
            bool wrote=false;
            if (initial!=query) {
                var write=prepare(initial,false);
                cancel.ThrowIfCancellationRequested();
                try { write(); wrote=true; }
                catch (Exception) {
                    throw new DeskError("SEARCH_WRITE_UNKNOWN","The field may have changed. No submit action was sent. Inspect again.","unknown");
                }
            }

            Action invoke;
            try {
                cancel.ThrowIfCancellationRequested();
                invoke=prepare(query,true);
                cancel.ThrowIfCancellationRequested();
            } catch (Exception e) when (wrote) {
                string code=(e as DeskError)?.Code ?? (e is OperationCanceledException ? "CANCELLED" : "PROVIDER_UNAVAILABLE");
                throw new DeskError("SEARCH_PARTIAL","Field write returned. Verification stopped ("+code+"). No submit sent. Inspect again.","partial");
            }
            try { invoke(); }
            catch (Exception) {
                throw new DeskError("SEARCH_INVOKE_UNKNOWN","The search may have been submitted. Inspect the result before taking another action.","unknown");
            }
            return wrote;
        }
    }
}
