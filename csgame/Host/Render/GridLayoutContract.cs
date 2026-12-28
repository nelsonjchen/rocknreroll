// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

// Opt-in source-derived geometry checks; no game scene or graphics required.
public partial class GridLayoutContract : Node
{
    public override void _Ready()
    {
        var owned = new List<U.GameObject>();
        try
        {
            int checks = 0;
            void Check(bool ok, string why) { checks++; if (!ok) throw new Exception(why); }
            U.RectTransform Rect(string name, U.Transform parent = null)
            {
                var go = new U.GameObject(name, true); owned.Add(go);
                if (parent != null) go.transform.SetParent(parent, false);
                return (U.RectTransform)go.transform;
            }
            void Cell(U.RectTransform child, float x, float y, U.Vector2 size)
            {
                var parent = (U.RectTransform)child.parent;
                Check(Math.Abs(child.localPosition.x + child.rect.xMin - parent.rect.xMin - x) < .002f, "Cell left inset");
                Check(Math.Abs(parent.rect.yMax - child.localPosition.y - child.rect.yMax - y) < .002f, "Cell top inset");
                Check(child.rect.size == size, "Fixed cell size overrides child preferred size");
                Check(child.anchorMin == U.Vector2.up && child.anchorMax == U.Vector2.up, "Grid drives both anchors to upper left");
            }
            var root = Rect("original collection grid"); root.sizeDelta = new U.Vector2(921, 795);
            var grid = root.gameObject.AddComponent<UI.GridLayoutGroup>();
            // Exercise the production type-tree reader, including inline
            // RectOffset fields; direct property setup would miss padding loss.
            using var imported = JsonDocument.Parse("""
                {"m_Padding":{"m_Left":20,"m_Right":0,"m_Top":20,"m_Bottom":0},
                 "m_CellSize":{"x":145,"y":145},"m_Spacing":{"x":38,"y":55},
                 "m_StartCorner":3,"m_StartAxis":1}
                """);
            new KatamariReroll.Data.FieldReader(null).Fill(grid, imported.RootElement, null);
            Check(grid.padding.left == 20 && grid.padding.top == 20 && grid.padding.right == 0 && grid.padding.bottom == 0, "Imported original padding reaches the public API");
            Check(grid.startCorner == UI.GridLayoutGroup.Corner.LowerRight && grid.startAxis == UI.GridLayoutGroup.Axis.Vertical, "Imported grid corner and axis survive decoding");
            var offset = new U.RectOffset(1, 2, 3, 4);
            using var partial = JsonDocument.Parse("""{"m_Left":7,"m_Bottom":9}""");
            new KatamariReroll.Data.FieldReader(null).Fill(offset, partial.RootElement, null);
            Check(offset.left == 7 && offset.right == 2 && offset.top == 3 && offset.bottom == 9 && offset.horizontal == 9 && offset.vertical == 12, "Inline offset fill preserves unspecified fields and derived sums");
            grid.startCorner = UI.GridLayoutGroup.Corner.UpperLeft; grid.startAxis = UI.GridLayoutGroup.Axis.Horizontal;
            var children = new List<U.RectTransform>();
            for (int i = 0; i < 20; i++)
            {
                var child = Rect("thumbnail " + i, root); child.sizeDelta = U.Vector2.zero;
                child.pivot = new U.Vector2(i % 3 * .5f, i % 2);
                child.gameObject.AddComponent<UI.LayoutElement>().preferredWidth = 999;
                children.Add(child);
            }
            NativeLayout.Refresh(root);
            for (int i = 0; i < 20; i++) Cell(children[i], 20 + i % 5 * 183, 20 + i / 5 * 200, grid.cellSize);
            // Reflow is invalidated by parent width and by every grid setting.
            root.sizeDelta = new U.Vector2(738, 795); NativeLayout.Refresh(root);
            Cell(children[4], 20, 220, grid.cellSize);
            children[0].gameObject.SetActive(false);
            children[1].gameObject.GetComponent<UI.LayoutElement>().ignoreLayout = true;
            NativeLayout.Refresh(root); Cell(children[2], 20, 20, grid.cellSize);
            grid.enabled = false; grid.spacing = U.Vector2.zero; NativeLayout.Refresh(root);
            Cell(children[3], 203, 20, grid.cellSize);
            grid.enabled = true; NativeLayout.Refresh(root); Cell(children[3], 165, 20, grid.cellSize);

            var small = Rect("corner and flow grid"); small.sizeDelta = new U.Vector2(100, 100);
            var layout = small.gameObject.AddComponent<UI.GridLayoutGroup>();
            layout.padding = new U.RectOffset(4, 6, 5, 7); layout.cellSize = new U.Vector2(10, 20); layout.spacing = new U.Vector2(2, 3);
            var slots = new List<U.RectTransform>();
            for (int i = 0; i < 7; i++) slots.Add(Rect("cell " + i, small));
            foreach (bool fixedColumns in new[] { true, false })
            foreach (bool horizontal in new[] { true, false })
            for (int corner = 0; corner < 4; corner++)
            for (int alignment = 0; alignment < 9; alignment++)
            {
                layout.constraint = fixedColumns ? UI.GridLayoutGroup.Constraint.FixedColumnCount : UI.GridLayoutGroup.Constraint.FixedRowCount;
                layout.constraintCount = fixedColumns ? 3 : 2;
                layout.startAxis = horizontal ? UI.GridLayoutGroup.Axis.Horizontal : UI.GridLayoutGroup.Axis.Vertical;
                layout.startCorner = (UI.GridLayoutGroup.Corner)corner; layout.childAlignment = (U.TextAnchor)alignment;
                NativeLayout.Refresh(small);
                int columns = fixedColumns ? 3 : 4, rows = fixedColumns ? 3 : 2;
                float startX = 4 + (90 - (columns * 12 - 2)) * (alignment % 3 * .5f);
                float startY = 5 + (88 - (rows * 23 - 3)) * (alignment / 3 * .5f);
                for (int i = 0; i < 7; i++)
                {
                    int x = horizontal ? i % columns : i / rows, y = horizontal ? i / columns : i % rows;
                    if (corner % 2 == 1) x = columns - 1 - x;
                    if (corner / 2 == 1) y = rows - 1 - y;
                    Cell(slots[i], startX + x * 12, startY + y * 23, layout.cellSize);
                }
            }
            layout.constraintCount = 0; Check(layout.constraintCount == 1, "Public count setter clamps to one");
            layout.constraint = UI.GridLayoutGroup.Constraint.Flexible; layout.startAxis = UI.GridLayoutGroup.Axis.Horizontal;
            layout.startCorner = UI.GridLayoutGroup.Corner.UpperLeft; layout.childAlignment = U.TextAnchor.UpperLeft;
            small.sizeDelta = new U.Vector2(68 - .0005f, 100); NativeLayout.Refresh(small);
            Cell(slots[5], 4, 28, layout.cellSize);
            small.sizeDelta = new U.Vector2(68 - .002f, 100); NativeLayout.Refresh(small);
            Cell(slots[4], 4, 28, layout.cellSize);
            var fitter = small.gameObject.AddComponent<UI.ContentSizeFitter>();
            fitter.horizontalFit = UI.ContentSizeFitter.FitMode.PreferredSize; fitter.verticalFit = UI.ContentSizeFitter.FitMode.PreferredSize;
            NativeLayout.Refresh(small); Check(small.rect.size == new U.Vector2(44, 78), "Flexible grid preferred width uses square-root columns, then height uses fitted width");
            fitter.horizontalFit = UI.ContentSizeFitter.FitMode.MinSize;
            NativeLayout.Refresh(small); Check(small.rect.size == new U.Vector2(20, 170), "Minimum grid width uses one column");
            layout.constraint = UI.GridLayoutGroup.Constraint.FixedRowCount; layout.constraintCount = 2;
            NativeLayout.Refresh(small); Check(small.rect.size == new U.Vector2(56, 55), "Fixed rows determine fitted width and height");
            GD.Print($"GRID_LAYOUT_CONTRACT_PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { foreach (var go in owned) if (go) U.Object.DestroyImmediate(go); }
    }
}
