namespace DocSet.Desktop.Acceptance;

public static class WindowPlacementGeometry
{
    public static (int Left, int Top, int Right, int Bottom) WorkspaceToScreen(
        int left, int top, int right, int bottom,
        int monitorLeft, int monitorTop, int workLeft, int workTop)
    {
        int offsetX = workLeft - monitorLeft;
        int offsetY = workTop - monitorTop;
        return (left + offsetX, top + offsetY, right + offsetX, bottom + offsetY);
    }

    public static string? ValidateNormalRectangle(
        int left, int top, int right, int bottom, int showCommand,
        int monitorLeft, int monitorTop, int monitorRight, int monitorBottom,
        int workLeft, int workTop, int workRight, int workBottom,
        out (int Left, int Top, int Right, int Bottom) screenRectangle)
    {
        screenRectangle = WorkspaceToScreen(left, top, right, bottom, monitorLeft, monitorTop, workLeft, workTop);
        if (right <= left || bottom <= top)
            return $"WINDOWPLACEMENT has an empty normal rectangle ({left},{top})-({right},{bottom}).";
        if (showCommand is not (1 or 2 or 3))
            return $"WINDOWPLACEMENT has unexpected show command {showCommand}.";
        bool intersects = screenRectangle.Right > workLeft && screenRectangle.Left < workRight &&
            screenRectangle.Bottom > workTop && screenRectangle.Top < workBottom;
        if (!intersects)
            return $"Initial WINDOWPLACEMENT normal rectangle {Format(screenRectangle)} does not intersect the monitor work area " +
                $"({workLeft},{workTop})-({workRight},{workBottom}); prepare a larger interactive desktop before running this scenario.";
        return null;
    }

    private static string Format((int Left, int Top, int Right, int Bottom) rectangle) =>
        $"({rectangle.Left},{rectangle.Top})-({rectangle.Right},{rectangle.Bottom})";
}
