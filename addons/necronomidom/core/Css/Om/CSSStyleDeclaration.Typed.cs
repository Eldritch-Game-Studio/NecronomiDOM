using System;
using NecronomiDom.Css.Values;

namespace NecronomiDom.Css.Om
{
    public sealed partial class CSSStyleDeclaration
    {
        /// <summary>Sets the immutable inline <c>transform: translate(xpx, ypx)</c> value without parsing CSS text.</summary>
        public void SetPixelTranslation(double x, double y)
        {
            EnsureWritable();
            if (!_propertyGrammar || _descriptorRule == "position-try" || !double.IsFinite(x) || !double.IsFinite(y)) return;
            var previous = GetSpecifiedValue("transform");
            if (previous is CssListValue { Separator: CssListSeparator.Space, Items.Count: 1 } list) previous = list.Items[0];
            // Serialized CSS rounds numbers; compare the stored coordinates rather than their text.
            if (GetPropertyPriority("transform").Length == 0 &&
                previous is CssFunctionValue { Name: "translate", Arguments: CssListValue { Separator: CssListSeparator.Comma, Items.Count: 2 } args } &&
                args.Items[0] is CssDimensionValue { Unit: "px" } previousX && previousX.Value.Equals(x) &&
                args.Items[1] is CssDimensionValue { Unit: "px" } previousY && previousY.Value.Equals(y)) return;
            var arguments = new CssListValue([new CssDimensionValue(x, "px"), new CssDimensionValue(y, "px")], CssListSeparator.Comma);
            var value = new CssListValue([new CssFunctionValue("translate", arguments)], CssListSeparator.Space);
            SetTypedProperty("transform", value);
        }

        /// <summary>Typed OM integration: caller validates the canonical longhand and value; no CSS text is parsed or serialized.</summary>
        internal void SetTypedProperty(string name, CssValue value)
        {
            EnsureWritable();
            Read();
            DropComputedLayout();
            for (var i = 0; i < _declarations.Count; i++)
            {
                var previous = _declarations[i];
                if (previous.Name != name) continue;
                var append = false;
                for (var j = i + 1; j < _declarations.Count; j++)
                    if (MappingConflicts(name, _declarations[j].Name)) { append = true; break; }
                BeforeChange?.Invoke();
                var declaration = ReferenceEquals(previous.Value, value) && !previous.Important ? previous : new CssDeclaration(name, value, false);
                if (append) { _declarations.RemoveAt(i); _declarations.Add(declaration); }
                else _declarations[i] = declaration;
                Changed?.Invoke();
                return;
            }
            BeforeChange?.Invoke();
            _declarations.Add(new CssDeclaration(name, value, false));
            Changed?.Invoke();
        }

        /// <summary>Typed OM deletion of a canonical property name, including shorthand longhands, without serializing an old value.</summary>
        internal void RemoveTypedProperty(string name)
        {
            EnsureWritable();
            Read();
            var definition = _propertyGrammar ? CssPropertyRegistry.Get(name) : null;
            var changed = false;
            if (definition?.IsShorthand == true)
                foreach (var longhand in Longhands(definition)) changed |= Remove(longhand, !changed);
            else changed = Remove(name, true);
            if (changed) Changed?.Invoke();
        }

        /// <summary>Typed OM clearing without CSS text parsing or serialization; observers fire once only when nonempty.</summary>
        internal void ClearTypedProperties()
        {
            EnsureWritable();
            Read();
            DropComputedLayout();
            if (_declarations.Count == 0) return;
            BeforeChange?.Invoke();
            _declarations.Clear();
            Changed?.Invoke();
        }
    }
}
