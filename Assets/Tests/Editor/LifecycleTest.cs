using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    // Edit Mode fixtures don't enter the player loop. Keep this out of the runtime API.
    internal static class LifecycleTest
    {
        internal static void Invoke(Component target, string method)
        {
            var callback = target.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(callback, $"{target.GetType().Name}.{method}");
            callback.Invoke(target, null);
        }
    }
}
