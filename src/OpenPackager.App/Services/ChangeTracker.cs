using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using OpenPackager.Core.Models;

namespace OpenPackager.App.Services;

/// <summary>Raises one event for any change anywhere in a project.</summary>
public sealed class ChangeTracker : IDisposable
{
    private readonly PackageProject project;
    private readonly HashSet<INotifyPropertyChanged> items = [];
    public event Action? Changed;

    public ChangeTracker(PackageProject project)
    {
        this.project = project;
        foreach (var settings in project.SettingsObjects()) Watch(settings);
        foreach (var collection in project.AllCollections())
        {
            ((INotifyCollectionChanged)collection).CollectionChanged += OnCollection;
            foreach (INotifyPropertyChanged item in collection) Watch(item);
        }
    }

    private void Watch(INotifyPropertyChanged item) { if (items.Add(item)) item.PropertyChanged += OnProperty; }
    private void Unwatch(INotifyPropertyChanged item) { if (items.Remove(item)) item.PropertyChanged -= OnProperty; }
    private void OnProperty(object? sender, PropertyChangedEventArgs e) => Changed?.Invoke();

    private void OnCollection(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (INotifyPropertyChanged item in e.OldItems ?? Array.Empty<object>()) Unwatch(item);
        foreach (INotifyPropertyChanged item in e.NewItems ?? Array.Empty<object>()) Watch(item);
        Changed?.Invoke();
    }

    public void Dispose()
    {
        Changed = null;
        foreach (var item in items.ToList()) Unwatch(item);
        foreach (var collection in project.AllCollections()) ((INotifyCollectionChanged)collection).CollectionChanged -= OnCollection;
    }
}
