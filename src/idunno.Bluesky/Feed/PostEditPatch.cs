// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Nodes;

namespace idunno.Bluesky.Feed;

/// <summary>Compares editable fields without round-tripping unrelated wire values.</summary>
internal static class PostEditPatch
{
    /// <summary>Checks that immutable fields are unchanged and existing self-labels have not been removed.</summary>
    internal static bool IsAllowed(JsonObject before, JsonObject after) =>
        FixedFieldsEqual(FixedFields(before), FixedFields(after)) && Labels(before).IsSubsetOf(Labels(after));

    /// <summary>Projects the fields the AppView requires to remain unchanged.</summary>
    private static JsonObject FixedFields(JsonObject post)
    {
        JsonObject fixedFields = (JsonObject)post.DeepClone();
        fixedFields.Remove("$type");
        fixedFields.Remove("text");
        fixedFields.Remove("langs");
        fixedFields.Remove("labels");
        if (fixedFields["facets"] is JsonArray facets)
        {
            foreach (JsonObject facet in facets.OfType<JsonObject>())
            {
                facet.Remove("index");
            }
        }

        RemoveAltText(fixedFields);

        return fixedFields;
    }

    /// <summary>Removes alt text recursively while leaving array positions intact.</summary>
    private static void RemoveAltText(JsonNode? value)
    {
        if (value is JsonObject obj)
        {
            obj.Remove("alt");
            foreach ((string _, JsonNode? child) in obj)
            {
                RemoveAltText(child);
            }
        }
        else if (value is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                RemoveAltText(item);
            }
        }
    }

    /// <summary>Identifies containers the AppView prunes; a JSON null is a value, not an empty container.</summary>
    private static bool IsEmptyContainer(JsonNode? value) => value switch
    {
        JsonArray array => array.Count == 0,
        JsonObject obj => obj.All(property => IsEmptyContainer(property.Value)),
        _ => false
    };

    /// <summary>Compares after ignoring empty containers without treating null array entries as pruned entries.</summary>
    private static bool FixedFieldsEqual(JsonNode? before, JsonNode? after)
    {
        if (IsEmptyContainer(before))
        {
            return IsEmptyContainer(after);
        }

        if (before is JsonObject oldObject && after is JsonObject newObject)
        {
            return oldObject.All(property => IsEmptyContainer(property.Value) ||
                    (newObject.TryGetPropertyValue(property.Key, out JsonNode? value) && FixedFieldsEqual(property.Value, value))) &&
                newObject.All(property => IsEmptyContainer(property.Value) ||
                    (oldObject.TryGetPropertyValue(property.Key, out JsonNode? value) && !IsEmptyContainer(value)));
        }

        if (before is JsonArray oldArray && after is JsonArray newArray)
        {
            return oldArray.Count == newArray.Count && oldArray.Zip(newArray, FixedFieldsEqual).All(equal => equal);
        }

        return JsonNode.DeepEquals(before, after);
    }

    /// <summary>Gets the self-label values that must survive a post edit.</summary>
    private static HashSet<string> Labels(JsonObject post)
    {
        HashSet<string> labels = [];
        if (post["labels"] is JsonObject container && container["values"] is JsonArray values)
        {
            foreach (JsonObject label in values.OfType<JsonObject>())
            {
                if (label["val"] is JsonValue value && value.TryGetValue(out string? name))
                {
                    labels.Add(name);
                }
            }
        }

        return labels;
    }

    /// <summary>Applies only the changes between two SDK projections to the original wire object.</summary>
    internal static void Apply(JsonObject before, JsonObject after, JsonObject target)
    {
        ApplyObject(before, after, target, isPost: true);

        if (after["labels"] is JsonObject incoming && incoming["values"] is JsonArray values)
        {
            HashSet<string> original = Labels(target);
            JsonObject? container = target["labels"] is JsonObject existingContainer ? existingContainer : null;
            foreach (JsonObject label in values.OfType<JsonObject>())
            {
                if (label["val"] is JsonValue value && value.TryGetValue(out string? name) && original.Add(name))
                {
                    if (container is null)
                    {
                        container = (JsonObject)incoming.DeepClone();
                        container.Remove("values");
                        target["labels"] = container;
                    }

                    if (container["values"] is not JsonArray existing)
                    {
                        existing = [];
                        container["values"] = existing;
                    }

                    existing.Add(label.DeepClone());
                }
            }
        }
    }

    /// <summary>Updates object properties without overwriting fields omitted by both SDK projections.</summary>
    private static void ApplyObject(JsonObject before, JsonObject after, JsonObject target, bool isPost = false)
    {
        foreach (string key in before.Select(property => property.Key).Union(after.Select(property => property.Key), StringComparer.Ordinal))
        {
            if (isPost && key is "$type" or "labels")
            {
                continue;
            }

            bool hadProperty = before.TryGetPropertyValue(key, out JsonNode? previous);
            bool hasProperty = after.TryGetPropertyValue(key, out JsonNode? next);
            if (hadProperty == hasProperty && JsonNode.DeepEquals(previous, next))
            {
                continue;
            }

            if (!hasProperty)
            {
                target.Remove(key);
            }
            else if (!ApplyChildren(previous, next, target[key]))
            {
                target[key] = next?.DeepClone();
            }
        }
    }

    /// <summary>Updates existing child nodes in place so unmodeled wire properties survive.</summary>
    private static bool ApplyChildren(JsonNode? before, JsonNode? after, JsonNode? target)
    {
        if (before is JsonObject oldObject && after is JsonObject newObject && target is JsonObject targetObject)
        {
            ApplyObject(oldObject, newObject, targetObject);
            return true;
        }

        if (before is not JsonArray oldArray || after is not JsonArray newArray ||
            target is not JsonArray targetArray || oldArray.Count != targetArray.Count)
        {
            return false;
        }

        for (int i = 0; i < Math.Min(oldArray.Count, newArray.Count); i++)
        {
            if (!JsonNode.DeepEquals(oldArray[i], newArray[i]) && !ApplyChildren(oldArray[i], newArray[i], targetArray[i]))
            {
                targetArray[i] = newArray[i]?.DeepClone();
            }
        }

        while (targetArray.Count > newArray.Count)
        {
            targetArray.RemoveAt(targetArray.Count - 1);
        }

        for (int i = targetArray.Count; i < newArray.Count; i++)
        {
            targetArray.Add(newArray[i]?.DeepClone());
        }

        return true;
    }
}
