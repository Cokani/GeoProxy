// GeoProxy V5 - AutoCAD 2022 (.NET Framework 4.8)
// Scope: LWPOLYLINE targets only for GPO / GTRIM / GEXTEND
// GPO: local-coordinate OFFSET with DrawJig preview (validated by user)
// GTRIM: local-coordinate trim for open LWPOLYLINE targets with width-aware preview
// GEXTEND: local-coordinate extend for open LWPOLYLINE targets with width-aware preview
// Preview geometry is held in memory and is never appended to the drawing database.
// Hover preview: ACI 6 (magenta); selected preview: ACI 1 (red), explicitly set on preview entities.
// V5: GTRIM highlight and GEXTEND extension preview explicitly preserve polyline width and entity lineweight.

using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.GraphicsInterface;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

[assembly: CommandClass(typeof(GeoProxy.Commands))]

namespace GeoProxy
{
    public class Commands
    {
        private const double GeomTol = 1e-7;

        [CommandMethod("GPO", CommandFlags.Modal)]
        public void GeoProxyOffset()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            try
            {
                PromptDoubleOptions dopt = new PromptDoubleOptions("\n输入偏移距离: ");
                dopt.AllowNegative = false;
                dopt.AllowZero = false;
                dopt.DefaultValue = 1.0;
                dopt.UseDefaultValue = true;
                PromptDoubleResult dres = ed.GetDouble(dopt);
                if (dres.Status != PromptStatus.OK) return;

                PromptEntityOptions eopt = new PromptEntityOptions("\n选择要偏移的二维多段线（LWPOLYLINE）: ");
                eopt.SetRejectMessage("\n请选择轻量多段线（LWPOLYLINE）。");
                eopt.AddAllowedClass(typeof(DbPolyline), false);
                PromptEntityResult eres = ed.GetEntity(eopt);
                if (eres.Status != PromptStatus.OK) return;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    Entity source = tr.GetObject(eres.ObjectId, OpenMode.ForRead) as Entity;
                    DbPolyline sourcePolyline = source as DbPolyline;
                    Curve sourceCurve = sourcePolyline as Curve;
                    if (sourcePolyline == null || sourceCurve == null) return;
                    if (sourcePolyline.Normal.DotProduct(Vector3d.ZAxis) < 0.999999)
                    {
                        ed.WriteMessage("\n当前版本仅支持位于 WCS XY 平面内的轻量多段线。");
                        return;
                    }

                    Point3d origin = GetEntityCenter(source);
                    Matrix3d toLocal = Matrix3d.Displacement(Point3d.Origin - origin);
                    Matrix3d toWorld = Matrix3d.Displacement(origin - Point3d.Origin);

                    Entity localEntity = source.Clone() as Entity;
                    localEntity.TransformBy(toLocal);
                    Curve localCurve = localEntity as Curve;
                    if (localCurve == null) { localEntity.Dispose(); return; }

                    try
                    {
                        OffsetSideJig jig = new OffsetSideJig(localCurve, dres.Value, Vector3d.ZAxis, toLocal, toWorld);
                        bool finished = false;
                        try
                        {
                            while (true)
                            {
                                PromptResult jres = ed.Drag(jig);
                                if (jig.FinishRequested) { finished = true; break; }
                                if (jres.Status != PromptStatus.OK) break;
                                jig.ToggleCurrentSelection();
                            }
                        }
                        catch { jig.DisposeAll(); throw; }
                        if (!finished || !jig.HasSelection)
                        {
                            jig.DisposeAll();
                            ed.WriteMessage("\n已取消偏移或未选择任何偏移方向。");
                            return;
                        }
                        DBObjectCollection offsetResults = jig.TakeSelectedResults();
                        if (offsetResults == null || offsetResults.Count == 0)
                        {
                            ed.WriteMessage("\n未生成有效偏移结果。");
                            return;
                        }

                        BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                        foreach (DBObject dbo in offsetResults)
                        {
                            Entity result = dbo as Entity;
                            if (result == null) { dbo.Dispose(); continue; }
                            result.TransformBy(toWorld);
                            result.SetPropertiesFrom(source);
                            space.AppendEntity(result);
                            tr.AddNewlyCreatedDBObject(result, true);
                        }
                        tr.Commit();
                        ed.WriteMessage("\nGeoProxy：偏移完成。");
                    }
                    finally { localEntity.Dispose(); }
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex) { ed.WriteMessage("\nGeoProxy 错误: " + ex.Message); }
            catch (System.Exception ex) { ed.WriteMessage("\nGeoProxy 异常: " + ex.Message); }
        }

        [CommandMethod("GTRIM", CommandFlags.Modal)]
        public void GeoProxyTrim()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;
            List<Entity> localBoundaries = new List<Entity>();
            Entity localTargetEntity = null;
            try
            {
                PromptSelectionOptions sopt = new PromptSelectionOptions();
                sopt.MessageForAdding = "\n选择剪切边界（可多选）: ";
                sopt.AllowDuplicates = false;
                PromptSelectionResult sres = ed.GetSelection(sopt);
                if (sres.Status != PromptStatus.OK) return;

                PromptEntityOptions topt = new PromptEntityOptions("\n选择要剪切的开放轻量多段线: ");
                topt.SetRejectMessage("\n请选择开放的轻量多段线（LWPOLYLINE）。");
                topt.AddAllowedClass(typeof(DbPolyline), false);
                PromptEntityResult tres = ed.GetEntity(topt);
                if (tres.Status != PromptStatus.OK) return;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    Entity source = tr.GetObject(tres.ObjectId, OpenMode.ForRead) as Entity;
                    DbPolyline sourcePolyline = source as DbPolyline;
                    Curve sourceCurve = sourcePolyline as Curve;
                    if (sourcePolyline == null || sourceCurve == null || sourcePolyline.Closed)
                    {
                        ed.WriteMessage("\nGTRIM 仅支持开放的二维轻量多段线；闭合多段线暂不处理。");
                        return;
                    }
                    if (sourcePolyline.Normal.DotProduct(Vector3d.ZAxis) < 0.999999)
                    {
                        ed.WriteMessage("\n当前版本仅支持位于 WCS XY 平面内的轻量多段线。");
                        return;
                    }

                    List<Entity> boundarySources = new List<Entity>();
                    foreach (ObjectId id in sres.Value.GetObjectIds())
                    {
                        if (id == tres.ObjectId) continue;
                        Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent is Curve) boundarySources.Add(ent);
                    }
                    if (boundarySources.Count == 0)
                    {
                        ed.WriteMessage("\n没有有效的剪切边界曲线。");
                        return;
                    }

                    Point3d origin = GetCombinedCenter(source, boundarySources);
                    Matrix3d toLocal = Matrix3d.Displacement(Point3d.Origin - origin);
                    Matrix3d toWorld = Matrix3d.Displacement(origin - Point3d.Origin);
                    localTargetEntity = source.Clone() as Entity;
                    localTargetEntity.TransformBy(toLocal);
                    Curve localTarget = localTargetEntity as Curve;
                    if (localTarget == null) return;

                    foreach (Entity boundary in boundarySources)
                    {
                        Entity clone = boundary.Clone() as Entity;
                        clone.TransformBy(toLocal);
                        localBoundaries.Add(clone);
                    }

                    Point3dCollection splitPoints = FindIntersections(localTarget, localBoundaries);
                    if (splitPoints.Count == 0)
                    {
                        ed.WriteMessage("\n目标曲线与剪切边界没有有效交点，未修改图形。");
                        return;
                    }

                    DBObjectCollection pieces = localTarget.GetSplitCurves(splitPoints);
                    if (pieces == null || pieces.Count < 2)
                    {
                        GeoProxyObjectUtils.DisposeCollection(pieces);
                        ed.WriteMessage("\n无法将目标曲线分段，未修改图形。");
                        return;
                    }

                    TrimSegmentJig jig = new TrimSegmentJig(pieces, localTarget, toLocal, toWorld);
                    bool finished = false;
                    try
                    {
                        while (true)
                        {
                            PromptResult jres = ed.Drag(jig);
                            if (jig.FinishRequested) { finished = true; break; }
                            if (jres.Status != PromptStatus.OK) break;
                            jig.ToggleCurrentSelection();
                        }
                        if (!finished || !jig.HasSelection)
                        {
                            jig.DisposeAll();
                            ed.WriteMessage("\n已取消剪切或未选择任何区段。");
                            return;
                        }

                        DBObjectCollection output = jig.TakeRemainingPieces();
                        if (output == null)
                        {
                            ed.WriteMessage("\nGTRIM：分段结果无法可靠分类，已放弃本次操作；原图未修改。");
                            return;
                        }
                        source.UpgradeOpen();
                        BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                        foreach (DBObject dbo in output)
                        {
                            Entity result = dbo as Entity;
                            if (result == null) { dbo.Dispose(); continue; }
                            result.TransformBy(toWorld);
                            result.SetPropertiesFrom(source);
                            space.AppendEntity(result);
                            tr.AddNewlyCreatedDBObject(result, true);
                        }
                        source.Erase();
                        tr.Commit();
                        ed.WriteMessage("\nGeoProxy：批量剪切完成。已选择区段一次性删除。");
                    }
                    finally { jig.DisposeAll(); }
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex) { ed.WriteMessage("\nGTRIM 错误: " + ex.Message); }
            catch (System.Exception ex) { ed.WriteMessage("\nGTRIM 异常: " + ex.Message); }
            finally
            {
                if (localTargetEntity != null) localTargetEntity.Dispose();
                DisposeEntityList(localBoundaries);
            }
        }

        [CommandMethod("GEXTEND", CommandFlags.Modal)]
        public void GeoProxyExtend()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;
            List<Entity> localBoundaries = new List<Entity>();
            Entity localTargetEntity = null;
            try
            {
                PromptSelectionOptions sopt = new PromptSelectionOptions();
                sopt.MessageForAdding = "\n选择延伸边界（可多选）: ";
                PromptSelectionResult sres = ed.GetSelection(sopt);
                if (sres.Status != PromptStatus.OK) return;

                PromptEntityOptions topt = new PromptEntityOptions("\n选择要延伸的开放轻量多段线: ");
                topt.SetRejectMessage("\n请选择开放的轻量多段线（LWPOLYLINE）。");
                topt.AddAllowedClass(typeof(DbPolyline), false);
                PromptEntityResult tres = ed.GetEntity(topt);
                if (tres.Status != PromptStatus.OK) return;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DbPolyline source = tr.GetObject(tres.ObjectId, OpenMode.ForRead) as DbPolyline;
                    if (source == null || source.Closed || source.NumberOfVertices < 2)
                    {
                        ed.WriteMessage("\nGEXTEND 仅支持至少包含两个顶点的开放轻量多段线。");
                        return;
                    }
                    if (source.Normal.DotProduct(Vector3d.ZAxis) < 0.999999)
                    {
                        ed.WriteMessage("\n当前版本仅支持位于 WCS XY 平面内的轻量多段线。");
                        return;
                    }

                    List<Entity> boundarySources = new List<Entity>();
                    foreach (ObjectId id in sres.Value.GetObjectIds())
                    {
                        if (id == tres.ObjectId) continue;
                        Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent is Curve) boundarySources.Add(ent);
                    }
                    if (boundarySources.Count == 0)
                    {
                        ed.WriteMessage("\n没有有效的延伸边界曲线。");
                        return;
                    }

                    Point3d origin = GetCombinedCenter(source, boundarySources);
                    Matrix3d toLocal = Matrix3d.Displacement(Point3d.Origin - origin);
                    Matrix3d toWorld = Matrix3d.Displacement(origin - Point3d.Origin);
                    localTargetEntity = source.Clone() as Entity;
                    localTargetEntity.TransformBy(toLocal);
                    DbPolyline localPolyline = localTargetEntity as DbPolyline;
                    if (localPolyline == null) return;

                    foreach (Entity boundary in boundarySources)
                    {
                        Entity clone = boundary.Clone() as Entity;
                        clone.TransformBy(toLocal);
                        localBoundaries.Add(clone);
                    }

                    ExtendPolylineJig jig = new ExtendPolylineJig(localPolyline, localBoundaries, toLocal, toWorld);
                    bool finished = false;
                    try
                    {
                        while (true)
                        {
                            PromptResult jres = ed.Drag(jig);
                            if (jig.FinishRequested) { finished = true; break; }
                            if (jres.Status != PromptStatus.OK) break;
                            jig.ToggleCurrentSelection();
                        }
                        if (!finished || jig.SelectedResults.Count == 0)
                        {
                            ed.WriteMessage("\n已取消延伸或未选择任何端部。");
                            return;
                        }

                        source.UpgradeOpen();
                        int lastVertex = source.NumberOfVertices - 1;
                        ExtendPick startPick = jig.GetSelected(true);
                        ExtendPick endPick = jig.GetSelected(false);
                        if (startPick != null)
                        {
                            Point3d p = startPick.Endpoint.TransformBy(toWorld).TransformBy(Matrix3d.WorldToPlane(source.Normal));
                            source.SetPointAt(0, new Point2d(p.X, p.Y));
                        }
                        if (endPick != null)
                        {
                            Point3d p = endPick.Endpoint.TransformBy(toWorld).TransformBy(Matrix3d.WorldToPlane(source.Normal));
                            source.SetPointAt(lastVertex, new Point2d(p.X, p.Y));
                        }
                        if (startPick != null && endPick != null && startPick.SegmentIndex == endPick.SegmentIndex)
                        {
                            double combinedBulge = Math.Tan((startPick.OriginalTheta + startPick.SweepDelta + endPick.SweepDelta) * 0.25);
                            source.SetBulgeAt(startPick.SegmentIndex, combinedBulge);
                        }
                        else
                        {
                            if (startPick != null) source.SetBulgeAt(startPick.SegmentIndex, startPick.ResultBulge);
                            if (endPick != null) source.SetBulgeAt(endPick.SegmentIndex, endPick.ResultBulge);
                        }
                        tr.Commit();
                        ed.WriteMessage("\nGeoProxy：批量延伸完成。已选择端部一次性更新。");
                    }
                    finally { jig.DisposePreview(); }
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex) { ed.WriteMessage("\nGEXTEND 错误: " + ex.Message); }
            catch (System.Exception ex) { ed.WriteMessage("\nGEXTEND 异常: " + ex.Message); }
            finally
            {
                if (localTargetEntity != null) localTargetEntity.Dispose();
                DisposeEntityList(localBoundaries);
            }
        }

        private static Point3d GetEntityCenter(Entity ent)
        {
            Extents3d ex = ent.GeometricExtents;
            return new Point3d((ex.MinPoint.X + ex.MaxPoint.X) * 0.5,
                               (ex.MinPoint.Y + ex.MaxPoint.Y) * 0.5,
                               (ex.MinPoint.Z + ex.MaxPoint.Z) * 0.5);
        }

        private static Point3d GetCombinedCenter(Entity target, List<Entity> others)
        {
            Extents3d ex = target.GeometricExtents;
            foreach (Entity ent in others) ex.AddExtents(ent.GeometricExtents);
            return new Point3d((ex.MinPoint.X + ex.MaxPoint.X) * 0.5,
                               (ex.MinPoint.Y + ex.MaxPoint.Y) * 0.5,
                               (ex.MinPoint.Z + ex.MaxPoint.Z) * 0.5);
        }

        private static Point3dCollection FindIntersections(Curve target, List<Entity> boundaries)
        {
            SortedDictionary<double, Point3d> ordered = new SortedDictionary<double, Point3d>();
            foreach (Entity ent in boundaries)
            {
                Curve boundary = ent as Curve;
                if (boundary == null) continue;
                Point3dCollection points = new Point3dCollection();
                target.IntersectWith(boundary, Intersect.OnBothOperands, points, IntPtr.Zero, IntPtr.Zero);
                foreach (Point3d p in points)
                {
                    try
                    {
                        Point3d onCurve = target.GetClosestPointTo(p, false);
                        double param = target.GetParameterAtPoint(onCurve);
                        if (param <= target.StartParam + GeomTol || param >= target.EndParam - GeomTol) continue;
                        bool duplicate = false;
                        foreach (KeyValuePair<double, Point3d> kv in ordered)
                        {
                            if (kv.Value.DistanceTo(onCurve) < 1e-6) { duplicate = true; break; }
                        }
                        if (!duplicate) ordered[param] = onCurve;
                    }
                    catch { }
                }
            }
            Point3dCollection result = new Point3dCollection();
            foreach (KeyValuePair<double, Point3d> kv in ordered) result.Add(kv.Value);
            return result;
        }

        private static void DisposeEntityList(List<Entity> entities)
        {
            foreach (Entity ent in entities) { try { ent.Dispose(); } catch { } }
            entities.Clear();
        }
    }

    // Shared helpers used by command and Jig classes. Keeping disposal in one
    // internal utility avoids private-member scope errors as the project grows.
    internal static class GeoProxyObjectUtils
    {
        internal static void DisposeCollection(DBObjectCollection collection)
        {
            if (collection == null) return;
            foreach (DBObject obj in collection)
            {
                if (obj == null) continue;
                try { obj.Dispose(); } catch { }
            }
        }
    }

    internal class OffsetSideJig : DrawJig
    {
        private readonly Curve _curve;
        private readonly double _distance;
        private readonly Vector3d _normal;
        private readonly Matrix3d _toLocal;
        private readonly Matrix3d _toWorld;
        private Point3d _cursor;
        private bool _hasPoint;
        private DBObjectCollection _preview = new DBObjectCollection();
        private readonly Dictionary<int, DBObjectCollection> _selected = new Dictionary<int, DBObjectCollection>();
        private int _side;
        public bool FinishRequested { get; private set; }
        public bool HasSelection { get { return _selected.Count > 0; } }

        public OffsetSideJig(Curve localCurve, double distance, Vector3d normal, Matrix3d toLocal, Matrix3d toWorld)
        { _curve = localCurve; _distance = distance; _normal = normal.GetNormal(); _toLocal = toLocal; _toWorld = toWorld; }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            JigPromptPointOptions opts = new JigPromptPointOptions("\n悬停预览，单击加入/取消该方向，Enter 批量执行，ESC 取消: ");
            opts.UserInputControls = UserInputControls.NullResponseAccepted;
            PromptPointResult res = prompts.AcquirePoint(opts);
            if (res.Status == PromptStatus.None) { FinishRequested = true; return SamplerStatus.Cancel; }
            if (res.Status != PromptStatus.OK) return SamplerStatus.Cancel;
            Point3d localPoint = res.Value.TransformBy(_toLocal);
            if (_hasPoint && localPoint.DistanceTo(_cursor) < 1e-8) return SamplerStatus.NoChange;
            _cursor = localPoint; _hasPoint = true; RebuildPreview(); return SamplerStatus.OK;
        }

        private void RebuildPreview()
        {
            GeoProxyObjectUtils.DisposeCollection(_preview);
            _preview = new DBObjectCollection();
            _side = 0;
            try
            {
                Point3d closest = _curve.GetClosestPointTo(_cursor, false);
                double param = _curve.GetParameterAtPoint(closest);
                Vector3d tangent = _curve.GetFirstDerivative(param).GetNormal();
                double signed = tangent.CrossProduct(_cursor - closest).DotProduct(_normal);
                if (Math.Abs(signed) < 1e-10) return;
                _side = signed > 0 ? -1 : 1;
                DBObjectCollection generated = _curve.GetOffsetCurves(_distance * _side);
                foreach (DBObject obj in generated)
                {
                    Entity previewEntity = obj as Entity;
                    if (previewEntity != null) previewEntity.ColorIndex = 6;
                    _preview.Add(obj);
                }
                generated.Clear();
            }
            catch { _side = 0; }
        }

        public void ToggleCurrentSelection()
        {
            if (_side == 0 || _preview.Count == 0) return;
            if (_selected.ContainsKey(_side))
            {
                GeoProxyObjectUtils.DisposeCollection(_selected[_side]);
                _selected.Remove(_side);
            }
            else
            {
                DBObjectCollection copy = new DBObjectCollection();
                foreach (DBObject obj in _preview)
                {
                    DBObject clone = (DBObject)obj.Clone();
                    Entity selectedEntity = clone as Entity;
                    if (selectedEntity != null) selectedEntity.ColorIndex = 1;
                    copy.Add(clone);
                }
                _selected[_side] = copy;
            }
            _hasPoint = false;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            draw.Geometry.PushModelTransform(_toWorld);
            try
            {
                foreach (KeyValuePair<int, DBObjectCollection> pair in _selected)
                    DrawCollection(draw, pair.Value, 1);
                if (_side != 0 && !_selected.ContainsKey(_side)) DrawCollection(draw, _preview, 6);
            }
            finally { draw.Geometry.PopModelTransform(); }
            return true;
        }

        private static void DrawCollection(WorldDraw draw, DBObjectCollection collection, short color)
        {
            foreach (DBObject obj in collection)
            {
                Entity ent = obj as Entity;
                if (ent == null) continue;
                draw.SubEntityTraits.Color = color;
                draw.SubEntityTraits.LineWeight = ent.LineWeight;
                draw.Geometry.Draw(ent);
            }
        }

        public DBObjectCollection TakeSelectedResults()
        {
            DBObjectCollection result = new DBObjectCollection();
            foreach (DBObjectCollection collection in _selected.Values)
            {
                foreach (DBObject obj in collection) result.Add(obj);
                collection.Clear();
            }
            _selected.Clear();
            DisposeAll();
            return result;
        }

        public void DisposeAll()
        {
            GeoProxyObjectUtils.DisposeCollection(_preview);
            foreach (DBObjectCollection collection in _selected.Values) GeoProxyObjectUtils.DisposeCollection(collection);
            _selected.Clear();
        }
    }

    internal class TrimSegmentJig : DrawJig
    {
        private readonly List<Curve> _pieces = new List<Curve>();
        private readonly Curve _sourceCurve;
        private readonly Matrix3d _toLocal;
        private readonly Matrix3d _toWorld;
        private readonly HashSet<int> _selected = new HashSet<int>();
        private readonly Dictionary<int, Entity> _selectedDisplay = new Dictionary<int, Entity>();
        private Point3d _cursor;
        private bool _hasPoint;
        private Entity _highlight;
        private int _hoverIndex = -1;
        private bool _disposed;
        public bool FinishRequested { get; private set; }
        public bool HasSelection { get { return _selected.Count > 0; } }

        public TrimSegmentJig(DBObjectCollection pieces, Curve sourceCurve, Matrix3d toLocal, Matrix3d toWorld)
        {
            _toLocal = toLocal;
            _toWorld = toWorld;
            _sourceCurve = sourceCurve.Clone() as Curve;
            foreach (DBObject obj in pieces)
            {
                Curve c = obj as Curve;
                if (c != null) _pieces.Add(c);
                else obj.Dispose();
            }
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            JigPromptPointOptions opts = new JigPromptPointOptions("\n悬停预览，单击加入/取消区段，Enter 批量执行，ESC 取消: ");
            opts.UserInputControls = UserInputControls.NullResponseAccepted;
            PromptPointResult res = prompts.AcquirePoint(opts);
            if (res.Status == PromptStatus.None) { FinishRequested = true; return SamplerStatus.Cancel; }
            if (res.Status != PromptStatus.OK) return SamplerStatus.Cancel;
            Point3d localPoint = res.Value.TransformBy(_toLocal);
            if (_hasPoint && localPoint.DistanceTo(_cursor) < 1e-8) return SamplerStatus.NoChange;
            _cursor = localPoint;
            _hasPoint = true;
            _hoverIndex = FindNearestPiece(_cursor);
            RebuildHighlight();
            return SamplerStatus.OK;
        }

        public void ToggleCurrentSelection()
        {
            if (_hoverIndex < 0) return;
            if (_selected.Contains(_hoverIndex))
            {
                _selected.Remove(_hoverIndex);
                Entity oldDisplay;
                if (_selectedDisplay.TryGetValue(_hoverIndex, out oldDisplay))
                {
                    oldDisplay.Dispose();
                    _selectedDisplay.Remove(_hoverIndex);
                }
            }
            else
            {
                _selected.Add(_hoverIndex);
                Entity sourcePiece = _pieces[_hoverIndex] as Entity;
                if (sourcePiece != null)
                {
                    Entity selectedDisplay = sourcePiece.Clone() as Entity;
                    if (selectedDisplay != null)
                    {
                        selectedDisplay.ColorIndex = 1;
                        _selectedDisplay[_hoverIndex] = selectedDisplay;
                    }
                }
            }
            _hasPoint = false;
            RebuildHighlight();
        }

        private int FindNearestPiece(Point3d point)
        {
            int best = -1; double bestDist = double.MaxValue;
            for (int i = 0; i < _pieces.Count; i++)
            {
                try
                {
                    Point3d q = _pieces[i].GetClosestPointTo(point, false);
                    double d = q.DistanceTo(point);
                    if (d < bestDist) { bestDist = d; best = i; }
                }
                catch { }
            }
            return best;
        }

        private void RebuildHighlight()
        {
            if (_highlight != null) { _highlight.Dispose(); _highlight = null; }
            if (_hoverIndex < 0 || _selected.Contains(_hoverIndex)) return;
            Entity piece = _pieces[_hoverIndex] as Entity;
            if (piece == null) return;
            _highlight = piece.Clone() as Entity;
            if (_highlight != null) _highlight.ColorIndex = 6;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            draw.Geometry.PushModelTransform(_toWorld);
            try
            {
                foreach (int index in _selected)
                {
                    Entity ent;
                    if (!_selectedDisplay.TryGetValue(index, out ent) || ent == null) continue;
                    draw.SubEntityTraits.Color = 1;
                    draw.SubEntityTraits.LineWeight = ent.LineWeight;
                    draw.Geometry.Draw(ent);
                }
                if (_highlight != null)
                {
                    draw.SubEntityTraits.Color = 6;
                    draw.SubEntityTraits.LineWeight = _highlight.LineWeight;
                    draw.Geometry.Draw(_highlight);
                }
            }
            finally { draw.Geometry.PopModelTransform(); }
            return true;
        }

        private class ParamInterval
        {
            public double Start;
            public double End;
        }

        private class ParamCut
        {
            public double Parameter;
            public Point3d Point;
        }

        public DBObjectCollection TakeRemainingPieces()
        {
            // Return an empty collection when the entire source is intentionally removed.
            // Return null only when the split/classification cannot be trusted; the caller
            // must then leave the original entity untouched.
            DBObjectCollection result = new DBObjectCollection();
            if (_selected.Count == 0 || _sourceCurve == null)
            {
                DisposeAll();
                return result;
            }

            DBObjectCollection split = null;
            try
            {
                double sourceStart = Math.Min(_sourceCurve.StartParam, _sourceCurve.EndParam);
                double sourceEnd = Math.Max(_sourceCurve.StartParam, _sourceCurve.EndParam);
                double paramSpan = Math.Max(1.0, sourceEnd - sourceStart);
                double paramTol = Math.Max(1e-10, paramSpan * 1e-10);
                double spatialTol = GetSpatialTolerance(_sourceCurve);

                // 1. Convert every selected preview piece into a source-curve parameter interval.
                //    This avoids midpoint-to-piece distance classification, which can lose
                //    fragments when several cuts are selected or are very close together.
                List<ParamInterval> intervals = new List<ParamInterval>();
                foreach (int index in _selected)
                {
                    if (index < 0 || index >= _pieces.Count)
                        throw new InvalidOperationException("选中区段索引超出范围。");

                    double p0, p1;
                    if (!TryGetSourceParameter(_pieces[index].StartPoint, spatialTol, out p0) ||
                        !TryGetSourceParameter(_pieces[index].EndPoint, spatialTol, out p1))
                        throw new InvalidOperationException("无法将选中区段端点映射回原始多段线。");

                    ParamInterval interval = new ParamInterval();
                    interval.Start = Math.Max(sourceStart, Math.Min(p0, p1));
                    interval.End = Math.Min(sourceEnd, Math.Max(p0, p1));
                    if (interval.End - interval.Start > paramTol)
                        intervals.Add(interval);
                }

                if (intervals.Count == 0)
                    throw new InvalidOperationException("没有得到有效的剪切区间。");

                // 2. Sort and merge touching/overlapping selected intervals.
                intervals.Sort(delegate(ParamInterval a, ParamInterval b)
                {
                    return a.Start.CompareTo(b.Start);
                });
                List<ParamInterval> merged = new List<ParamInterval>();
                foreach (ParamInterval current in intervals)
                {
                    if (merged.Count == 0 || current.Start > merged[merged.Count - 1].End + paramTol)
                    {
                        ParamInterval copy = new ParamInterval();
                        copy.Start = current.Start;
                        copy.End = current.End;
                        merged.Add(copy);
                    }
                    else if (current.End > merged[merged.Count - 1].End)
                    {
                        merged[merged.Count - 1].End = current.End;
                    }
                }

                // 3. Build only the outer boundaries of the selected intervals.
                //    Cuts are explicitly sorted by source parameter before GetSplitCurves.
                List<ParamCut> cuts = new List<ParamCut>();
                foreach (ParamInterval interval in merged)
                {
                    if (interval.Start > sourceStart + paramTol)
                    {
                        ParamCut cut = new ParamCut();
                        cut.Parameter = interval.Start;
                        cut.Point = _sourceCurve.GetPointAtParameter(interval.Start);
                        cuts.Add(cut);
                    }
                    if (interval.End < sourceEnd - paramTol)
                    {
                        ParamCut cut = new ParamCut();
                        cut.Parameter = interval.End;
                        cut.Point = _sourceCurve.GetPointAtParameter(interval.End);
                        cuts.Add(cut);
                    }
                }
                cuts.Sort(delegate(ParamCut a, ParamCut b)
                {
                    return a.Parameter.CompareTo(b.Parameter);
                });

                Point3dCollection cutPoints = new Point3dCollection();
                double previousParameter = double.NegativeInfinity;
                foreach (ParamCut cut in cuts)
                {
                    if (cut.Parameter - previousParameter <= paramTol) continue;
                    cutPoints.Add(cut.Point);
                    previousParameter = cut.Parameter;
                }

                // If the selected intervals cover the complete open polyline, an empty
                // result is valid and the caller will erase the original entity.
                if (cutPoints.Count == 0)
                {
                    bool coversWholeSource = merged.Count == 1 &&
                        merged[0].Start <= sourceStart + paramTol &&
                        merged[0].End >= sourceEnd - paramTol;
                    if (coversWholeSource)
                    {
                        return result;
                    }
                    throw new InvalidOperationException("剪切区间没有形成有效内部切点。");
                }

                split = _sourceCurve.GetSplitCurves(cutPoints);
                if (split == null || split.Count != cutPoints.Count + 1)
                    throw new InvalidOperationException("原生分段结果数量与切点数量不一致。");

                // 4. Classify every returned fragment by its midpoint parameter on the
                //    original source curve. A fragment is removed iff its parameter lies
                //    inside one of the merged selected intervals.
                foreach (DBObject obj in split)
                {
                    Curve fragment = obj as Curve;
                    if (fragment == null)
                        throw new InvalidOperationException("分段结果包含非曲线对象。");

                    double fragmentMid = (fragment.StartParam + fragment.EndParam) * 0.5;
                    Point3d midPoint = fragment.GetPointAtParameter(fragmentMid);
                    double sourceParameter;
                    if (!TryGetSourceParameter(midPoint, spatialTol * 10.0, out sourceParameter))
                        throw new InvalidOperationException("无法将分段中点映射回原始多段线。");

                    bool remove = false;
                    foreach (ParamInterval interval in merged)
                    {
                        if (sourceParameter >= interval.Start - paramTol &&
                            sourceParameter <= interval.End + paramTol)
                        {
                            remove = true;
                            break;
                        }
                    }

                    if (remove) fragment.Dispose();
                    else result.Add(fragment);
                }
                split.Clear();
                return result;
            }
            catch
            {
                GeoProxyObjectUtils.DisposeCollection(result);
                result = null;
                return null;
            }
            finally
            {
                if (split != null) GeoProxyObjectUtils.DisposeCollection(split);
                DisposeAll();
            }
        }

        private bool TryGetSourceParameter(Point3d point, double spatialTolerance, out double parameter)
        {
            parameter = 0.0;
            try
            {
                Point3d projected = _sourceCurve.GetClosestPointTo(point, false);
                if (projected.DistanceTo(point) > spatialTolerance) return false;
                parameter = _sourceCurve.GetParameterAtPoint(projected);
                return true;
            }
            catch { return false; }
        }

        private static double GetSpatialTolerance(Curve curve)
        {
            try
            {
                Extents3d ext = curve.GeometricExtents;
                double dx = ext.MaxPoint.X - ext.MinPoint.X;
                double dy = ext.MaxPoint.Y - ext.MinPoint.Y;
                double dz = ext.MaxPoint.Z - ext.MinPoint.Z;
                double scale = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                return Math.Max(1e-7, scale * 1e-10);
            }
            catch { return 1e-6; }
        }

        public void DisposeAll()
        {
            if (_disposed) return;
            _disposed = true;
            if (_highlight != null) { try { _highlight.Dispose(); } catch { } _highlight = null; }
            foreach (Entity display in _selectedDisplay.Values) { try { display.Dispose(); } catch { } }
            _selectedDisplay.Clear();
            foreach (Curve c in _pieces) { try { c.Dispose(); } catch { } }
            _pieces.Clear();
            if (_sourceCurve != null) { try { _sourceCurve.Dispose(); } catch { } }
        }
    }

    internal class ExtendPick
    {
        public bool IsStart;
        public Point3d Endpoint;
        public double ResultBulge;
        public double OriginalTheta;
        public double SweepDelta;
        public int SegmentIndex;
        public DbPolyline Preview;
    }

    internal class ExtendPolylineJig : DrawJig
    {
        private readonly DbPolyline _source;
        private readonly List<Entity> _boundaries;
        private readonly Matrix3d _toLocal;
        private readonly Matrix3d _toWorld;
        private readonly DbPolyline _previewSegment;
        private readonly Dictionary<bool, ExtendPick> _selected = new Dictionary<bool, ExtendPick>();
        private bool _hasPoint;
        private Point3d _cursor;
        private bool _valid;
        private bool _extendStart;
        private Point3d _resultEndpoint;
        private double _resultBulge;
        private double _sweepDelta;
        private double _originalTheta;
        private double _previewBulge;
        private int _segmentIndex;
        public bool FinishRequested { get; private set; }
        public List<ExtendPick> SelectedResults { get { return new List<ExtendPick>(_selected.Values); } }
        public ExtendPick GetSelected(bool start) { ExtendPick p; return _selected.TryGetValue(start, out p) ? p : null; }

        public ExtendPolylineJig(DbPolyline source, List<Entity> boundaries, Matrix3d toLocal, Matrix3d toWorld)
        {
            _source = source;
            _boundaries = boundaries;
            _toLocal = toLocal;
            _toWorld = toWorld;
            _previewSegment = new DbPolyline();
            _previewSegment.SetDatabaseDefaults();
            _previewSegment.Normal = _source.Normal;
            _previewSegment.Elevation = _source.Elevation;
            _previewSegment.LineWeight = _source.LineWeight;
            _previewSegment.ColorIndex = 6;
            _previewSegment.AddVertexAt(0, new Point2d(0, 0), 0, 0, 0);
            _previewSegment.AddVertexAt(1, new Point2d(0, 0), 0, 0, 0);
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            JigPromptPointOptions opts = new JigPromptPointOptions("\n悬停预览，单击加入/取消该端延伸，Enter 批量执行，ESC 取消: ");
            opts.UserInputControls = UserInputControls.NullResponseAccepted;
            PromptPointResult res = prompts.AcquirePoint(opts);
            if (res.Status == PromptStatus.None) { FinishRequested = true; return SamplerStatus.Cancel; }
            if (res.Status != PromptStatus.OK) return SamplerStatus.Cancel;
            Point3d localCursor = res.Value.TransformBy(_toLocal);
            if (_hasPoint && localCursor.DistanceTo(_cursor) < 1e-8) return SamplerStatus.NoChange;
            _cursor = localCursor;
            _hasPoint = true;
            RebuildPreview();
            return SamplerStatus.OK;
        }

        public void ToggleCurrentSelection()
        {
            if (!_valid) return;
            if (_selected.ContainsKey(_extendStart))
            {
                ExtendPick oldPick = _selected[_extendStart];
                if (oldPick.Preview != null) oldPick.Preview.Dispose();
                _selected.Remove(_extendStart);
            }
            else
            {
                ExtendPick pick = new ExtendPick();
                pick.IsStart = _extendStart;
                pick.Endpoint = _resultEndpoint;
                pick.ResultBulge = _resultBulge;
                pick.OriginalTheta = _originalTheta;
                pick.SweepDelta = _sweepDelta;
                pick.SegmentIndex = _segmentIndex;
                pick.Preview = _previewSegment.Clone() as DbPolyline;
                if (pick.Preview != null) pick.Preview.ColorIndex = 1;
                _selected[_extendStart] = pick;
            }
            _hasPoint = false;
        }

        private void RebuildPreview()
        {
            _valid = false;
            int count = _source.NumberOfVertices;
            if (count < 2) return;
            Point3d first = _source.GetPoint3dAt(0);
            Point3d second = _source.GetPoint3dAt(1);
            Point3d penultimate = _source.GetPoint3dAt(count - 2);
            Point3d last = _source.GetPoint3dAt(count - 1);
            _extendStart = _cursor.DistanceTo(first) <= _cursor.DistanceTo(last);
            _segmentIndex = _extendStart ? 0 : count - 2;
            SegmentType segmentType = _source.GetSegmentType(_segmentIndex);
            Point3d endpoint = _extendStart ? first : last;
            Point3d adjacent = _extendStart ? second : penultimate;
            Point3d newPoint;
            _previewBulge = 0;
            _resultBulge = _source.GetBulgeAt(_segmentIndex);
            _sweepDelta = 0;
            _originalTheta = 4.0 * Math.Atan(_source.GetBulgeAt(_segmentIndex));

            if (segmentType == SegmentType.Line)
            {
                Vector3d direction = (endpoint - adjacent).GetNormal();
                if (!TryFindRayIntersection(endpoint, direction, out newPoint)) return;
                _resultBulge = 0;
                _previewBulge = 0;
            }
            else if (segmentType == SegmentType.Arc)
            {
                if (!TryFindArcExtension(_segmentIndex, _extendStart, out newPoint, out _previewBulge, out _resultBulge)) return;
            }
            else return;

            _resultEndpoint = newPoint;
            Point3d previewStart = _extendStart ? newPoint : endpoint;
            Point3d previewEnd = _extendStart ? endpoint : newPoint;
            _previewSegment.SetPointAt(0, new Point2d(previewStart.X, previewStart.Y));
            _previewSegment.SetPointAt(1, new Point2d(previewEnd.X, previewEnd.Y));
            _previewSegment.SetBulgeAt(0, _previewBulge);

            if (_source.ConstantWidth > 0) _previewSegment.ConstantWidth = _source.ConstantWidth;
            else
            {
                double endpointWidth = _extendStart ? _source.GetStartWidthAt(0) : _source.GetEndWidthAt(count - 2);
                _previewSegment.ConstantWidth = 0;
                _previewSegment.SetStartWidthAt(0, endpointWidth);
                _previewSegment.SetEndWidthAt(0, endpointWidth);
            }
            _valid = true;
        }

        private bool TryFindRayIntersection(Point3d endpoint, Vector3d direction, out Point3d result)
        {
            result = Point3d.Origin;
            Ray ray = new Ray();
            try
            {
                ray.BasePoint = endpoint;
                ray.UnitDir = direction;
                double best = double.MaxValue;
                foreach (Entity boundary in _boundaries)
                {
                    Point3dCollection points = new Point3dCollection();
                    ray.IntersectWith(boundary, Intersect.OnBothOperands, points, IntPtr.Zero, IntPtr.Zero);
                    foreach (Point3d p in points)
                    {
                        double along = (p - endpoint).DotProduct(direction);
                        if (along > 1e-7 && along < best) { best = along; result = p; }
                    }
                }
                return best < double.MaxValue;
            }
            catch { return false; }
            finally { ray.Dispose(); }
        }

        private bool TryFindArcExtension(int segmentIndex, bool extendStart, out Point3d result,
                                         out double extensionBulge, out double totalBulge)
        {
            result = Point3d.Origin;
            extensionBulge = 0;
            totalBulge = _source.GetBulgeAt(segmentIndex);
            Point3d p0 = _source.GetPoint3dAt(segmentIndex);
            Point3d p1 = _source.GetPoint3dAt(segmentIndex + 1);
            double bulge = _source.GetBulgeAt(segmentIndex);
            double theta = 4.0 * Math.Atan(bulge);
            Vector2d chord = new Vector2d(p1.X - p0.X, p1.Y - p0.Y);
            double chordLength = chord.Length;
            if (chordLength < 1e-10 || Math.Abs(theta) < 1e-10) return false;
            double tangent = Math.Tan(theta * 0.5);
            if (Math.Abs(tangent) < 1e-12) return false;
            Vector2d left = new Vector2d(-chord.Y / chordLength, chord.X / chordLength);
            Point3d midpoint = new Point3d((p0.X + p1.X) * 0.5, (p0.Y + p1.Y) * 0.5, p0.Z);
            double offset = chordLength / (2.0 * tangent);
            Point3d center = new Point3d(midpoint.X + left.X * offset, midpoint.Y + left.Y * offset, midpoint.Z);
            double radius = center.DistanceTo(p0);
            if (radius < 1e-10) return false;
            double startAngle = Math.Atan2(p0.Y - center.Y, p0.X - center.X);
            double endAngle = Math.Atan2(p1.Y - center.Y, p1.X - center.X);
            double sign = theta >= 0 ? 1.0 : -1.0;
            Circle circle = new Circle(center, Vector3d.ZAxis, radius);
            try
            {
                double bestDelta = double.MaxValue;
                Point3d bestPoint = Point3d.Origin;
                foreach (Entity boundary in _boundaries)
                {
                    Point3dCollection points = new Point3dCollection();
                    circle.IntersectWith(boundary, Intersect.OnBothOperands, points, IntPtr.Zero, IntPtr.Zero);
                    foreach (Point3d p in points)
                    {
                        double angle = Math.Atan2(p.Y - center.Y, p.X - center.X);
                        double delta;
                        if (extendStart) delta = sign > 0 ? NormalizeAngle(startAngle - angle) : NormalizeAngle(angle - startAngle);
                        else delta = sign > 0 ? NormalizeAngle(angle - endAngle) : NormalizeAngle(endAngle - angle);
                        if (delta <= 1e-8 || delta >= bestDelta) continue;
                        if (Math.Abs(theta) + delta >= (2.0 * Math.PI - 1e-7)) continue;
                        bestDelta = delta;
                        bestPoint = p;
                    }
                }
                if (bestDelta == double.MaxValue) return false;
                result = bestPoint;
                _sweepDelta = sign * bestDelta;
                extensionBulge = Math.Tan(_sweepDelta * 0.25);
                totalBulge = Math.Tan((theta + _sweepDelta) * 0.25);
                return true;
            }
            catch { return false; }
            finally { circle.Dispose(); }
        }

        private static double NormalizeAngle(double angle)
        {
            double twoPi = 2.0 * Math.PI;
            angle %= twoPi;
            if (angle < 0) angle += twoPi;
            return angle;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            draw.Geometry.PushModelTransform(_toWorld);
            try
            {
                if (_valid && !_selected.ContainsKey(_extendStart))
                {
                    draw.SubEntityTraits.Color = 6;
                    draw.SubEntityTraits.LineWeight = _previewSegment.LineWeight;
                    draw.Geometry.Draw(_previewSegment);
                }
                foreach (ExtendPick pick in _selected.Values)
                {
                    if (pick.Preview == null) continue;
                    draw.SubEntityTraits.Color = 1;
                    draw.SubEntityTraits.LineWeight = pick.Preview.LineWeight;
                    draw.Geometry.Draw(pick.Preview);
                }
            }
            finally { draw.Geometry.PopModelTransform(); }
            return true;
        }

        public void DisposePreview()
        {
            if (_previewSegment != null) _previewSegment.Dispose();
            foreach (ExtendPick pick in _selected.Values)
                if (pick.Preview != null) { try { pick.Preview.Dispose(); } catch { } }
            _selected.Clear();
        }
    }

}
