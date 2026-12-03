package dev.spotifyhud;

/** Mouse event (x, y, button) shared by the screens. */
static final class Ev {
    public final double x;
    public final double y;
    public final int button;
    Ev(double x, double y, int button) {
        this.x = x;
        this.y = y;
        this.button = button;
    }
    public double x() { return x; }
    public double y() { return y; }
    public int button() { return button; }

}
