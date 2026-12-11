using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Project.Tests.EditMode
{
    public class ObjectPoolTests
    {
        private GameObject rootGo;
        private readonly List<GameObject> createdObjects = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            rootGo = new GameObject("PoolTestRoot");
            createdObjects.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < createdObjects.Count; i++)
            {
                if (createdObjects[i] != null)
                    Object.DestroyImmediate(createdObjects[i]);
            }

            if (rootGo != null)
                Object.DestroyImmediate(rootGo);
        }

        private Transform CreateItem()
        {
            GameObject go = new GameObject($"PooledItem_{createdObjects.Count}");
            createdObjects.Add(go);
            return go.transform;
        }

        [Test]
        public void GetAndRelease_ReusesPrewarmedInstances_WithoutExtraAllocations()
        {
            ObjectPool<Transform> pool = new ObjectPool<Transform>(
                CreateItem,
                rootTransform: rootGo.transform,
                initialCapacity: 3);

            Assert.AreEqual(3, pool.CountAll);
            Assert.AreEqual(3, pool.CountInactive);
            Assert.AreEqual(0, pool.CountActive);

            Transform a = pool.Get();
            Transform b = pool.Get();
            Transform c = pool.Get();

            Assert.AreEqual(3, pool.CountAll);
            Assert.AreEqual(0, pool.CountInactive);
            Assert.AreEqual(3, pool.CountActive);
            Assert.IsTrue(a.gameObject.activeSelf);

            Assert.IsTrue(pool.Release(b));
            Assert.IsFalse(b.gameObject.activeSelf);
            Assert.AreEqual(1, pool.CountInactive);
            Assert.AreEqual(2, pool.CountActive);

            Transform reused = pool.Get();
            Assert.AreSame(b, reused);
            Assert.AreEqual(3, pool.CountAll);
        }

        [Test]
        public void Release_CalledTwiceOnSameInstance_PreventsDoubleFreeCorruption()
        {
            int releaseCallbackCount = 0;
            ObjectPool<Transform> pool = new ObjectPool<Transform>(
                CreateItem,
                onRelease: _ => releaseCallbackCount++,
                rootTransform: rootGo.transform,
                initialCapacity: 2);

            Transform item = pool.Get();
            Assert.AreEqual(1, pool.CountActive);
            Assert.AreEqual(1, pool.CountInactive);

            bool firstRelease = pool.Release(item);
            bool secondRelease = pool.Release(item);

            Assert.IsTrue(firstRelease);
            Assert.IsFalse(secondRelease);
            Assert.AreEqual(1, releaseCallbackCount);
            Assert.AreEqual(2, pool.CountInactive);
            Assert.AreEqual(0, pool.CountActive);

            // Ensure two Gets do not return the same instance twice
            Transform firstGet = pool.Get();
            Transform secondGet = pool.Get();
            Assert.AreNotSame(firstGet, secondGet);
        }

        [Test]
        public void GetAndRelease_InvokesCallbacksCorrectly()
        {
            int getCount = 0;
            int releaseCount = 0;

            ObjectPool<Transform> pool = new ObjectPool<Transform>(
                CreateItem,
                onGet: _ => getCount++,
                onRelease: _ => releaseCount++,
                rootTransform: rootGo.transform,
                initialCapacity: 1);

            Assert.AreEqual(0, getCount);
            Assert.AreEqual(0, releaseCount);

            Transform item = pool.Get();
            Assert.AreEqual(1, getCount);
            Assert.AreEqual(0, releaseCount);

            pool.Release(item);
            Assert.AreEqual(1, getCount);
            Assert.AreEqual(1, releaseCount);
        }
    }
}
