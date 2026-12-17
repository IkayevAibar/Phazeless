using Phazeless.Feedback;
using UnityEditor;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// A recording put into Resources/Sounds/&lt;kind&gt;/ is imported so that the game can read its
    /// samples and make it fit (<see cref="SoundBank"/>, <see cref="SoundMix.Import"/>): decompressed on
    /// load, one channel, 44.1 kHz, no compression. A folder whose name is not a kind is reported.
    /// </summary>
    public sealed class SoundClipImport : AssetPostprocessor
    {
        public const string Root = "Assets/_Phazeless/Resources/" + SoundBank.Folder + "/";

        void OnPreprocessAudio()
        {
            if (!assetPath.StartsWith(Root)) return;
            var importer = (AudioImporter)assetImporter;
            string folder = assetPath.Substring(Root.Length);
            int slash = folder.IndexOf('/');
            if (slash < 0 || !System.Enum.TryParse<SoundKind>(folder.Substring(0, slash), out _))
                Debug.LogWarning($"[PhazelessFeedback] {assetPath}: not in a folder named after a kind (Resources/Sounds/BladeOnBlade/, ...): it is not used");
            importer.forceToMono = true;
            importer.loadInBackground = false;
            var settings = importer.defaultSampleSettings;
            settings.loadType = AudioClipLoadType.DecompressOnLoad;
            settings.compressionFormat = AudioCompressionFormat.PCM;
            settings.preloadAudioData = true;
            settings.sampleRateSetting = AudioSampleRateSetting.OverrideSampleRate;
            settings.sampleRateOverride = (uint)SoundSynth.Rate;
            importer.defaultSampleSettings = settings;
        }
    }
}
