using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using NexusDock.Models;

namespace NexusDock.Views
{
    internal static class ListIcons
    {
        internal record Symbol(string Id, string Path);
        internal record Pack(string Name, Symbol[] Icons);

        // Stable pack-qualified keys keep saved selections independent of display order.
        internal static readonly Pack[] BuiltIn =
        {
            new("Gaming", new Symbol[]
            {
                new("Swords","M3,3 L7,4 19,16 16,19 4,7 Z M14,20 L20,14 M18,18 L22,22 M4,14 L10,20 M6,18 L2,22 M5,16 L9,12 M8,19 L12,15 M12,9 L17,4 21,3 20,7 15,12"),
                new("Controller","M7,6 H17 Q20,6 21,11 L22,17 Q22,21 18,18 L15,15 H9 L6,18 Q2,21 2,17 L3,11 Q4,6 7,6 Z M5,11 H9 M7,9 V13 M15,12 h0.3 M18,10 h0.3"),
                new("Shield","M12,2 L21,6 V11 Q20,18 12,22 Q4,18 3,11 V6 Z M8,11 L11,14 16,9"),
                new("Crown","M4,16 L2,6 8,10 12,3 16,10 22,6 20,16 Z M5,20 H19"),
                new("Target","M12,4 A8,8 0 1 0 12,20 A8,8 0 1 0 12,4 M12,2 V7 M12,17 V22 M2,12 H7 M17,12 H22 M12,12 h0.3"),
                new("Trophy","M6,3 H18 V9 C18,18 6,18 6,9 Z M6,5 H2 Q2,12 6,12 M18,5 H22 Q22,12 18,12 M12,16 V21 M7,21 H17"),
                new("Bolt","M14,2 L4,14 H11 L10,22 20,10 H13 Z"),
                new("Die","M4,3 H20 Q21,3 21,5 V19 Q21,21 19,21 H5 Q3,21 3,19 V5 Q3,3 4,3 Z M7,7 h0.4 M16,7 h0.4 M12,12 h0.4 M7,17 h0.4 M16,17 h0.4"),
                new("Castle","M3,3 V9 L5,11 V21 H19 V11 L21,9 V3 H17 V6 H14 V3 H10 V6 H7 V3 Z M10,21 V16 Q12,13 14,16 V21"),
                new("Crystal","M2,9 L7,4 H17 L22,9 12,21 Z M2,9 H22 M12,21 L8,9 12,4 16,9 Z")
            }),
            new("Dev", new Symbol[]
            {
                new("Code","M7,6 L2,12 7,18 M17,6 L22,12 17,18 M14,3 L10,21"),
                new("Terminal","M4,5 L11,12 4,19 M12,19 H21"),
                new("Braces","M9,3 Q6,3 6,6 V10 L3,12 6,14 V18 Q6,21 9,21 M15,3 Q18,3 18,6 V10 L21,12 18,14 V18 Q18,21 15,21"),
                new("Chip","M5,5 H19 V19 H5 Z M9,9 H15 V15 H9 Z M9,2 V5 M15,2 V5 M9,19 V22 M15,19 V22 M2,9 H5 M2,15 H5 M19,9 H22 M19,15 H22"),
                new("Branch","M6,7 V17 M6,7 A2,2 0 1 1 6,3 A2,2 0 1 1 6,7 M6,17 A2,2 0 1 1 6,21 A2,2 0 1 1 6,17 M18,7 A2,2 0 1 1 18,3 A2,2 0 1 1 18,7 M18,7 C18,16 6,10 6,17"),
                new("Database","M4,6 A8,3 0 1 0 20,6 A8,3 0 1 0 4,6 V18 A8,3 0 0 0 20,18 V6 M4,12 A8,3 0 0 0 20,12"),
                new("Cloud","M7,19 C0,19 1,10 6,10 C6,1 19,2 18,11 C24,11 23,19 18,19 Z"),
                new("Cube","M12,2 L21,7 V17 L12,22 3,17 V7 Z M3,7 L12,12 21,7 M12,12 V22"),
                new("Window","M2,4 H22 V20 H2 Z M2,9 H22 M7,9 V20"),
                new("Server","M3,3 H21 V10 H3 Z M3,14 H21 V21 H3 Z M7,6.5 H9 M7,17.5 H9")
            }),
            new("Create", new Symbol[]
            {
                new("Pen","M3,21 L6,9 15,5 19,9 15,18 Z M3,21 L10,14 M13,4 L15,2 22,9 20,11 Z"),
                new("Camera","M3,7 H7 L9,4 H15 L17,7 H21 V20 H3 Z M8,13 A4,4 0 1 1 16,13 A4,4 0 1 1 8,13"),
                new("Music","M9,17 V6 L20,3 V15 M9,17 A3,3 0 1 1 3,17 A3,3 0 1 1 9,17 M20,15 A3,3 0 1 1 14,15 A3,3 0 1 1 20,15"),
                new("Layers","M2,7 L12,2 22,7 12,12 Z M2,12 L12,17 22,12 M2,17 L12,22 22,17"),
                new("Film","M3,3 H21 V21 H3 Z M7,3 V21 M17,3 V21 M3,9 H7 M17,9 H21 M3,15 H7 M17,15 H21"),
                new("Photo","M3,3 H21 V21 H3 Z M3,17 L9,11 13,15 16,12 21,17 M15,7 H16"),
                new("Wave","M3,10 V14 M7,6 V18 M12,2 V22 M17,7 V17 M21,10 V14"),
                new("Spark","M10,3 Q10,12 2,13 Q10,14 10,22 Q11,14 19,13 Q11,12 10,3 Z M19,2 V8 M16,5 H22"),
                new("Video","M2,5 H15 V19 H2 Z M15,10 L22,6 V18 L15,14"),
                new("Pencil","M3,21 L4,16 17,3 21,7 8,20 Z M14,6 L18,10 M4,16 L8,20")
            }),
            new("General", new Symbol[]
            {
                new("Home","M2,11 L12,2 22,11 M5,9 V21 H10 V14 H14 V21 H19 V9"),
                new("Folder","M2,5 H9 L12,8 H22 V20 H2 Z"),
                new("Work","M2,8 H22 V20 H2 Z M8,8 V4 H16 V8 M2,12 L12,15 22,12 M12,14 V17"),
                new("Mail","M2,5 H22 V19 H2 Z M2,6 L12,14 22,6"),
                new("Chat","M3,4 H21 V17 H10 L4,21 V17 H3 Z M7,9 H17 M7,13 H13"),
                new("Star","M12,2 L15,9 22,9 17,14 18,21 12,17 6,21 7,14 2,9 9,9 Z"),
                new("Clock","M12,2 A10,10 0 1 1 12,22 A10,10 0 1 1 12,2 M12,6 V12 L16,15"),
                new("Calendar","M3,5 H21 V21 H3 Z M3,10 H21 M8,2 V7 M16,2 V7 M8,15 H10"),
                new("Grid","M3,3 H10 V10 H3 Z M14,3 H21 V10 H14 Z M3,14 H10 V21 H3 Z M14,14 H21 V21 H14 Z"),
                new("Bookmark","M6,3 H18 V21 L12,17 6,21 Z")
            })
        };

        private static readonly Dictionary<string, Geometry> Shapes = new();
        private static readonly Rect Bounds = new(0, 0, 32, 32);

        private static Geometry Shape(Symbol icon)
        {
            if (Shapes.TryGetValue(icon.Path, out var shape)) return shape;
            var pen = new Pen(Brushes.Black, 2.1)
            {
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
            };
            shape = Geometry.Parse(icon.Path).GetWidenedPathGeometry(pen);
            shape.Transform = new TranslateTransform(4, 4);
            shape.Freeze();
            Shapes.Add(icon.Path, shape);
            return shape;
        }

        internal static Symbol Lookup(string key)
        {
            foreach (var pack in BuiltIn)
                foreach (var icon in pack.Icons)
                    if (key == pack.Name + "/" + icon.Id) return icon;
            return null;
        }

        internal static ImageSource Draw(Symbol symbol, AppList list, Brush primary, Brush accent)
        {
            Brush ColorFor(string choice) => choice switch
            {
                "Primary" => primary,
                "Accent" => accent,
                _ => null
            };
            var body = ColorFor(list.TileColor);
            var ink = ColorFor(list.SymbolColor);
            if (body == null && ink == null) ink = primary;
            if (body is SolidColorBrush tileBrush && ink is SolidColorBrush symbolBrush &&
                tileBrush.Color == symbolBrush.Color) ink = null;
            var shape = Shape(symbol);
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                dc.DrawRectangle(Brushes.Transparent, null, Bounds);
                if (body != null)
                {
                    Geometry tile = new RectangleGeometry(Bounds, 6, 6);
                    if (ink == null)
                        tile = Geometry.Combine(tile, shape, GeometryCombineMode.Exclude, null);
                    dc.DrawGeometry(body, null, tile);
                }
                if (ink != null)
                    dc.DrawGeometry(ink, null, shape);
            }
            var image = new DrawingImage(drawing);
            image.Freeze();
            return image;
        }
    }
}
