using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;
using UniVRM10;

namespace VmmPatches.Runtime
{
    public sealed class MotionTrack
    {
        public string name;
        public Quaternion[] rotations;
        public Vector3[] positions;
        public Vector3[] scales;
    }

    public sealed class MotionClip
    {
        public string model;
        public float duration;
        public int fps;
        public MotionTrack[] tracks;

        public bool Matches(string name)
        {
            return String.IsNullOrEmpty(model) || model == "*" ||
                String.Equals(name, model, StringComparison.OrdinalIgnoreCase);
        }

        public bool Valid()
        {
            double count = Math.Round((double)duration * fps);
            if (!(count >= 1 && count < Int32.MaxValue) || fps <= 0 ||
                Math.Abs(count - (double)duration * fps) > .01 || tracks == null || tracks.Length == 0)
                return false;
            return tracks.All(t => t != null && !String.IsNullOrEmpty(t.name) &&
                t.rotations != null && (t.rotations.Length == count || t.rotations.Length == count + 1) &&
                (t.positions == null || t.positions.Length == t.rotations.Length) &&
                (t.scales == null || t.scales.Length == t.rotations.Length)) &&
                tracks.Select(t => t.name).Distinct().Count() == tracks.Length;
        }

        public double Frame(double seconds)
        {
            return (seconds % duration) / duration * Math.Round((double)duration * fps);
        }
    }

    [DefaultExecutionOrder(32000)]
    public sealed class BoneMotionPlayer : MonoBehaviour
    {
        private MotionClip clip;
        private Transform[] bones;
        private float start;

        public static void Attach(Vrm10Instance avatar)
        {
            try
            {
                var options = PatchConfig.Instance.boneMotion;
                if (!options.enabled || !avatar || avatar.GetComponent<BoneMotionPlayer>()) return;
                var clips = options.clips;
                if (clips.Length == 0)
                {
                    string path = PatchConfig.Resolve(options.file);
                    if (!File.Exists(path)) return;
                    clips = new[] { JsonConvert.DeserializeObject<MotionClip>(File.ReadAllText(path)) };
                }
                var lookup = avatar.GetComponentsInChildren<Transform>(true).ToLookup(t => t.name);
                foreach (var item in clips)
                {
                    if (item == null || !item.Valid() || !item.Matches(avatar.Vrm.Meta.Name)) continue;
                    if (item.tracks.Any(t => lookup[t.name].Count() != 1)) continue;
                    var resolved = item.tracks.Select(t => lookup[t.name].Single()).ToArray();
                    var player = avatar.gameObject.AddComponent<BoneMotionPlayer>();
                    player.bones = resolved;
                    player.start = Time.unscaledTime;
                    player.clip = item;
                    PatchConfig.Log("Playing " + resolved.Length + " motion tracks");
                    return;
                }
            }
            catch (Exception e) { PatchConfig.Log("Motion skipped: " + e.Message); }
        }

        private void LateUpdate()
        {
            if (clip == null) return;
            double frame = clip.Frame(Time.unscaledTime - start);
            int a = (int)frame;
            float t = (float)(frame - a);
            for (int i = 0; i < bones.Length; i++)
            {
                Transform bone = bones[i];
                if (!bone) continue;
                MotionTrack track = clip.tracks[i];
                int b = (a + 1) % track.rotations.Length;
                bone.localRotation = Quaternion.Slerp(track.rotations[a], track.rotations[b], t);
                if (track.positions != null) bone.localPosition = Vector3.Lerp(track.positions[a], track.positions[b], t);
                if (track.scales != null) bone.localScale = Vector3.Lerp(track.scales[a], track.scales[b], t);
            }
        }
    }
}
