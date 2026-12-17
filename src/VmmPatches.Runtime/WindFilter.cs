using System;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UniVRM10;
using UniGLTF.SpringBoneJobs.Blittables;

namespace VmmPatches.Runtime
{
    public static class WindFilter
    {
        private static Transform cachedRoot;
        private static VRM10SpringBoneJoint[] joints;

        public static bool Matches(string name, string[] prefixes)
        {
            foreach (string prefix in prefixes)
                if (!String.IsNullOrEmpty(prefix) && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private static bool Excluded(Transform bone, Transform root, string[] prefixes)
        {
            for (var current = bone; current; current = current.parent)
            {
                if (Matches(current.name, prefixes)) return true;
                if (current == root) break;
            }
            return false;
        }

        public static void SetModelLevel(IVrm10SpringBoneRuntime runtime, Transform root, BlittableModelLevel settings)
        {
            runtime.SetModelLevel(root, settings);
            var options = PatchConfig.Instance.windFilter;
            if (!options.enabled || !root) return;
            try
            {
                if (root != cachedRoot)
                {
                    var model = root.GetComponent<Vrm10Instance>();
                    if (!model || (options.modelNames.Length != 0 &&
                        !options.modelNames.Contains(model.Vrm.Meta.Name, StringComparer.OrdinalIgnoreCase))) return;
                    joints = model.SpringBone.Springs.SelectMany(s => s.Joints)
                        .Where(j => j && Excluded(j.transform, root, options.excludeBonePrefixes)).Distinct().ToArray();
                    cachedRoot = root;
                }
                // Change only the runtime joint parameters, never the serialized rest gravity.
                Vector3 wind = settings.ExternalForce;
                foreach (var j in joints)
                {
                    if (!j) continue;
                    Vector3 g = j.m_gravityDir * j.m_gravityPower - wind;
                    runtime.SetJointLevel(j.transform, new BlittableJointMutable(
                        stiffnessForce: j.m_stiffnessForce, gravityPower: g.magnitude,
                        gravityDir: g.normalized, dragForce: j.m_dragForce, radius: j.m_jointRadius));
                }
            }
            catch (Exception e) { PatchConfig.Log("Wind: " + e.Message); }
        }

        public static void Reset(Component wind)
        {
            if (!PatchConfig.Instance.windFilter.enabled) return;
            try
            {
                var field = wind.GetType().GetField("_instance", BindingFlags.Instance | BindingFlags.NonPublic);
                var model = field == null ? null : field.GetValue(wind) as Vrm10Instance;
                if (model && model.transform == cachedRoot)
                    SetModelLevel(model.Runtime.SpringBone, model.transform, new BlittableModelLevel());
            }
            catch (Exception e) { PatchConfig.Log("Wind reset: " + e.Message); }
        }
    }
}
