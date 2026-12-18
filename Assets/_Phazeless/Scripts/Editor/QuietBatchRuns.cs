using UnityEditor;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// An editor started from the command line (-batchmode: the tests, a build) makes no sound:
    /// nobody is listening, and somebody may be working at this machine. The Game view's mute is
    /// put back as it was when that editor quits, so an editor opened by hand is not affected.
    /// </summary>
    [InitializeOnLoad]
    static class QuietBatchRuns
    {
        static QuietBatchRuns()
        {
            if (!Application.isBatchMode) return;
            bool was = EditorUtility.audioMasterMute;
            EditorUtility.audioMasterMute = true;
            Debug.Log("[Phazeless] batch mode: the editor's sound is muted");
            EditorApplication.quitting += () => EditorUtility.audioMasterMute = was;
        }
    }
}
