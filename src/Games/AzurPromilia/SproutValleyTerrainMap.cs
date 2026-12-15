using System;
using System.Collections.Generic;
using System.IO;
using OpenCvSharp;

namespace ApapNext.Games.AzurPromilia;

public enum TerrainKind : byte
{
    Unwalkable = 0,
    Water = 1,
    ClimbLedge = 2,
    Ground = 3,
    Road = 4
}

public sealed class SproutValleyTerrainMap
{
    private readonly TerrainKind[] _cells;

    public int Width { get; }
    public int Height { get; }

    public SproutValleyTerrainMap(int width, int height, TerrainKind[] cells)
    {
        Width = width;
        Height = height;
        _cells = cells;
    }

    public static SproutValleyTerrainMap? TryLoadFromPng(string pngPath)
    {
        if (!File.Exists(pngPath))
            return null;

        using var mat = Cv2.ImRead(pngPath, ImreadModes.Unchanged);
        if (mat.Empty())
            return null;

        var w = mat.Cols;
        var h = mat.Rows;
        var cells = new TerrainKind[w * h];

        if (mat.Channels() == 1)
        {
            mat.GetArray(out byte[] gray);
            for (var i = 0; i < gray.Length; i++)
                cells[i] = ClassifyGray(gray[i]);
        }
        else
        {
            using var grayMat = new Mat();
            Cv2.CvtColor(mat, grayMat, mat.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
            grayMat.GetArray(out byte[] gray);
            for (var i = 0; i < gray.Length; i++)
                cells[i] = ClassifyGray(gray[i]);
        }

        return new SproutValleyTerrainMap(w, h, cells);
    }

    private static TerrainKind ClassifyGray(byte v) => v <= 4
        ? (TerrainKind)v
        : v switch
        {
            <= 15 => TerrainKind.Unwalkable,
            <= 60 => TerrainKind.Water,
            <= 120 => TerrainKind.ClimbLedge,
            <= 200 => TerrainKind.Ground,
            _ => TerrainKind.Road
        };

    public TerrainKind GetTerrain(int gx, int gy)
    {
        if (gx < 0 || gx >= Width || gy < 0 || gy >= Height)
            return TerrainKind.Unwalkable;
        return _cells[gy * Width + gx];
    }

    public bool IsWalkable(int gx, int gy)
    {
        var t = GetTerrain(gx, gy);
        return t == TerrainKind.Ground || t == TerrainKind.Road || t == TerrainKind.ClimbLedge;
    }

    public IReadOnlyList<WorldPoint2D>? FindWorldPath(double startX, double startZ, double goalX, double goalZ)
    {
        var startCell = SproutValleyMapProjection.WorldToGrid(startX, startZ);
        var goalCell = SproutValleyMapProjection.WorldToGrid(goalX, goalZ);
        var gridPath = GridAStar.FindPath(Width, Height, IsWalkable, startCell, goalCell);
        if (gridPath is null)
            return null;

        var worldPath = new List<WorldPoint2D>(gridPath.Count);
        foreach (var cell in gridPath)
            worldPath.Add(SproutValleyMapProjection.GridToWorld(cell.X, cell.Y));
        return worldPath;
    }
}

