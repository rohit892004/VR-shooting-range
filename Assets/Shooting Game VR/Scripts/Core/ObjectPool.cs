using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Generic zero-allocation Component pool backed by a pre-warmed Stack and double-free guard.
/// </summary>
public class ObjectPool<T> where T : Component
{
    private readonly Stack<T> inactive = new Stack<T>();
    private readonly HashSet<T> inactiveSet = new HashSet<T>();
    private readonly Func<T> createFunc;
    private readonly Action<T> onGet;
    private readonly Action<T> onRelease;
    private readonly Transform rootTransform;

    public int CountInactive => inactive.Count;
    public int CountActive { get; private set; }
    public int CountAll { get; private set; }

    public ObjectPool(
        Func<T> createFunc,
        Action<T> onGet = null,
        Action<T> onRelease = null,
        Transform rootTransform = null,
        int initialCapacity = 0)
    {
        this.createFunc = createFunc ?? throw new ArgumentNullException(nameof(createFunc));
        this.onGet = onGet;
        this.onRelease = onRelease;
        this.rootTransform = rootTransform;

        if (initialCapacity > 0)
            Prewarm(initialCapacity);
    }

    public void Prewarm(int count)
    {
        while (CountAll < count)
        {
            T item = createFunc();
            if (item == null)
                break;

            if (rootTransform != null && item.transform.parent != rootTransform)
                item.transform.SetParent(rootTransform, false);

            item.gameObject.SetActive(false);
            if (inactiveSet.Add(item))
                inactive.Push(item);
            CountAll++;
        }
    }

    public T Get()
    {
        T item;
        if (inactive.Count > 0)
        {
            item = inactive.Pop();
            inactiveSet.Remove(item);
        }
        else
        {
            item = createFunc();
            if (item == null)
                return null;

            if (rootTransform != null && item.transform.parent != rootTransform)
                item.transform.SetParent(rootTransform, false);

            CountAll++;
        }

        item.gameObject.SetActive(true);
        CountActive++;
        onGet?.Invoke(item);
        return item;
    }

    public bool Release(T item)
    {
        if (item == null)
            return false;

        // Guard against double-free corruption if Release() is called twice for the same instance.
        if (!inactiveSet.Add(item))
            return false;

        onRelease?.Invoke(item);
        item.gameObject.SetActive(false);

        if (rootTransform != null && item.transform.parent != rootTransform)
            item.transform.SetParent(rootTransform, false);

        inactive.Push(item);
        if (CountActive > 0)
            CountActive--;

        return true;
    }

    public bool ContainsInactive(T item)
    {
        return item != null && inactiveSet.Contains(item);
    }
}
