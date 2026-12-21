using UnityEngine;

namespace Tuanzi.ResolutionTweak;

internal readonly struct PresentGeometry
{
    public readonly Vector4 NormalizedRect;
    public readonly bool HasLetterbox;
    private readonly Rect _content;
    private readonly Vector2 _mouseScale;

    public PresentGeometry(int sourceW, int sourceH, int screenW, int screenH)
    {
        float scale = Mathf.Min((float)screenW / sourceW, (float)screenH / sourceH);
        float w = sourceW * scale, h = sourceH * scale;
        // Snap subpixel borders away for near-identical ratios such as 1366:768 and 16:9.
        if (screenW - w < 1f) w = screenW;
        if (screenH - h < 1f) h = screenH;
        float x = (screenW - w) * 0.5f, y = (screenH - h) * 0.5f;
        _content = new Rect(x, y, w, h);
        HasLetterbox = x > 0 || y > 0;
        _mouseScale = new Vector2(screenW / w, screenH / h);
        NormalizedRect = new Vector4(x / screenW, y / screenH, w / screenW, h / screenH);
    }

    // Keep the other axis intact when dragging into a black bar.
    public Vector3 ClampDrag(Vector3 raw, float width, float height) =>
        new(Mathf.Clamp01((raw.x - _content.x) / _content.width) * width,
            Mathf.Clamp01((raw.y - _content.y) / _content.height) * height, 0f);

    // Futile still multiplies by logicalSize / Screen.size after this transform.
    public Vector3 MapMouse(Vector3 raw) => _content.Contains(raw)
        ? new Vector3((raw.x - _content.x) * _mouseScale.x, (raw.y - _content.y) * _mouseScale.y, raw.z)
        : new Vector3(-10000f, -10000f, 0f);
}
