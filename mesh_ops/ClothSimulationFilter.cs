// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using g3;

namespace gs
{
    /// <summary>
    /// Ground filter for airborne / drone LiDAR point clouds, after Zhang et al., "An Easy-to-Use Airborne
    /// LiDAR Data Filtering Method Based on Cloth Simulation" (2016). The cloud is turned upside down and a
    /// cloth (grid of particles moving vertically) falls onto it under gravity; springs between neighbour
    /// particles keep the cloth stiff, so it bridges buildings, vehicles and vegetation (which are holes
    /// in the inverted cloud) and settles on the terrain. Points close to the cloth are ground.
    ///
    /// Each particle collides with the lowest point (highest after inversion) near it. Rigidness is the
    /// number of spring relaxation passes per time step (1 soft .. 3 stiff); the fall speed is limited so
    /// that a long fall (deep pits) does not push the cloth through the springs onto objects. Steep faces,
    /// which the stiff cloth cannot follow, are handled by a post-processing step (SlopeStep).
    ///
    /// Limits: an object on a steep face whose height is less than about the slope times ClothResolution
    /// (eg a 2.5 m object on a 51 degree face with a 1 m cloth) cannot be told from the face; and the
    /// slope post-processing spreads upwards onto objects lower than SlopeStep (eg light vehicles, 1.5 m: use a
    /// SlopeStep below the lowest object height that matters). Low, wide objects (eg a 3 m high building
    /// 20 m wide with a 1 m cloth) let the cloth sag onto them: raise Rigidness. Low outliers (multipath points below the
    /// ground) hold the cloth up around them: remove them first. Non-finite points are not ground.
    /// </summary>
    public class ClothSimulationFilter
    {
        public IList<Vector3d> Points;

        // Units (#1786): the defaults of ClothResolution, ClassThreshold, SlopeStep and SlopeStepDown are absolute lengths in
        // the units of the points, chosen for metres and an airborne cloud of about 1 point per square metre; for another unit or
        // point spacing, scale all four with the cloud (eg for millimetres multiply them by 1000).

        /// <summary> particle spacing of the cloth (about the point spacing or a bit larger); default 1, a length in the units of the points (metres) </summary>
        public double ClothResolution = 1.0;
        /// <summary> spring relaxation passes per time step (1 soft .. 3 stiff); 2 works for hills and open pits </summary>
        public int Rigidness = 2;
        /// <summary> points within this vertical distance of the cloth are ground; default 0.5, a length in the units of the points (metres) </summary>
        public double ClassThreshold = 0.5;
        /// <summary> iterations after the cloth fell over the whole relief at its maximum speed </summary>
        public int MaxIterations = 500;
        public double TimeStep = 0.65;
        /// <summary>
        /// Post-processing for steep slopes: unsettled cloth particles next to settled ones are settled on
        /// the terrain if it rises there by less than SlopeStep above the settled neighbour (continuous
        /// terrain; objects like buildings and vehicles have larger steps), or falls by less than
        /// SlopeStepDown: objects stand up from the ground, so going down (eg from a crest down a steep
        /// face) is terrain. 0 = off. Default 1.5, a length in the units of the points (metres).
        /// </summary>
        public double SlopeStep = 1.5;
        /// <summary> see SlopeStep: largest drop per ClothResolution that is still followed (steep faces); a length in the units of the points, like SlopeStep and ClassThreshold: the caller scales it with the cloud (#1854) </summary>
        public double SlopeStepDown = 20;
        /// <summary>
        /// Opt-in (#1786): ClothResolution, ClassThreshold, SlopeStep and SlopeStepDown are multiples of the point spacing
        /// estimated from the cloud (PointSpacing: the median distance to the 6th nearest distinct point divided by sqrt(6 / pi), the side
        /// of the area per point, as PointCloudNormals.Spacing), not
        /// lengths: their defaults 1, 0.5, 1.5 and 20 then give the cloth the spacing of the points, and the classification
        /// scales with the cloud (the same in metres or millimetres, and bit for bit at power-of-two scales). For about one point
        /// per square metre the spacing is about 1, so the defaults are close to the absolute ones. Off by default.
        /// </summary>
        public bool LengthsInPointSpacings = false;

        // share of the height difference each of two movable particles moves per relaxation pass
        // (a movable particle next to a settled one moves twice as far), about as in the original CSF
        const double SpringFactor = 0.4;

        public Func<bool> CancelF = () => { return false; };

        // outputs
        public bool[] IsGround;
        /// <summary> final cloth: height (in original orientation) at grid node (i,j) = ClothOrigin + ClothResolution * (i,j) </summary>
        public double[,] ClothHeight;
        public Vector2d ClothOrigin;
        public int Iterations;
        /// <summary> the point spacing the last Compute estimated (LengthsInPointSpacings); 0 when it is off or Compute refused the input
        /// before the estimate or in it; kept when a later step fails (MaxCells, a cancel) </summary>
        public double PointSpacing;
        /// <summary> why the last Compute() returned false (names the option for an invalid one); null after a success </summary>
        public string Error;


        /// <summary> largest cloth (particles); Compute fails for larger ones (bounds / ClothResolution) </summary>
        public static double MaxCells = 1 << 28;


        public ClothSimulationFilter(IList<Vector3d> points)
        {
            Points = points;
        }


        /// <summary>
        /// Classifies Points. False (and the outputs reset, nothing of an earlier run) for no points, no finite point, a cloth
        /// larger than MaxCells, a cancel, or invalid options: ClothResolution not finite and positive, TimeStep zero or not finite (it is
        /// used squared, so a negative step is the positive one), ClassThreshold not finite and non-negative, SlopeStep or SlopeStepDown NaN.
        /// A negative MaxIterations counts as 0. Error says why it returned false (null Points and a null CancelF are refused there too).
        /// </summary>
        public bool Compute()
        {
            // the outputs of an earlier run must not survive a failure (#1786)
            IsGround = null; ClothHeight = null; ClothOrigin = Vector2d.Zero; Iterations = 0; Error = null; PointSpacing = 0;
            if (Points == null)
                return fail("Points is null");
            if (CancelF == null)
                return fail("CancelF is null");
            int n = Points.Count;
            if (n == 0)
                return fail("no points");
            string invalid = InvalidOption();
            if (invalid != null)
                return fail(invalid);

            // bounds; heights relative to a local reference (UTM). Non-finite points are skipped.
            bool[] valid = new bool[n];
            AxisAlignedBox3d bounds = AxisAlignedBox3d.Empty;
            for (int k = 0; k < n; ++k) {
                Vector3d p = Points[k];
                valid[k] = p.IsFinite;   // (each component: their sum overflows for finite large values)
                if (valid[k]) bounds.Contain(p);
            }
            int nValid = 0;
            foreach (bool v in valid) if (v) nValid++;
            if (nValid == 0)
                return fail("no point is finite");
            // the lengths, in the units of the points (LengthsInPointSpacings: multiples of the spacing)
            double unit = 1;
            if (LengthsInPointSpacings) {
                unit = point_spacing(valid);
                if (!(unit > 0) || double.IsInfinity(unit))
                    return fail("LengthsInPointSpacings: the point spacing could not be estimated (fewer than " + (SpacingNeighbour + 1)
                        + " different finite points, or their extent is outside the range of doubles)");
                PointSpacing = unit;
            }
            double r = ClothResolution * unit;
            classThreshold = ClassThreshold * unit; slopeStep = SlopeStep * unit; slopeStepDown = SlopeStepDown * unit;
            // (the products can overflow or underflow where the options alone are valid: the checks of InvalidOption again)
            if (!(r > 0) || double.IsInfinity(r))
                return fail("LengthsInPointSpacings: ClothResolution * PointSpacing must be finite and positive (is " + r + ")");
            if (double.IsInfinity(classThreshold))
                return fail("LengthsInPointSpacings: ClassThreshold * PointSpacing must be finite (is " + classThreshold + ")");
            const int margin = 2;
            // eg a 70 km corridor at 1 m: the cloth would not fit in memory (and nx * ny overflows int)
            if (!((Math.Ceiling(bounds.Width / r) + 2 * margin + 1) * (Math.Ceiling(bounds.Height / r) + 2 * margin + 1) <= MaxCells))
                return fail("the cloth (bounds / ClothResolution) has more than MaxCells = " + MaxCells + " particles");
            ClothOrigin = new Vector2d(bounds.Min.x - margin * r, bounds.Min.y - margin * r);
            int nx = MathUtil.ToIntSaturating(Math.Ceiling(bounds.Width / r)) + 2 * margin + 1;
            int ny = MathUtil.ToIntSaturating(Math.Ceiling(bounds.Height / r)) + 2 * margin + 1;
            double zref = bounds.Max.z;

            // inverted heights (z' = zref - z >= 0): the collision height of a particle is the highest
            // inverted point (the lowest point) within half a cell; the cloth falls onto the inverted cloud
            double[] collide = new double[nx * ny];
            for (int k = 0; k < collide.Length; ++k)
                collide[k] = double.NaN;
            for (int k = 0; k < n; ++k) {
                if (valid[k] == false) continue;
                Vector3d p = Points[k];
                int i = clampi(MathUtil.ToIntSaturating(Math.Round((p.x - ClothOrigin.x) / r)), nx), j = clampi(MathUtil.ToIntSaturating(Math.Round((p.y - ClothOrigin.y) / r)), ny);
                int c = i + nx * j;
                double zi = zref - p.z;
                if (double.IsNaN(collide[c]) || zi > collide[c])
                    collide[c] = zi;
            }
            fill_empty(collide, nx, ny);
            if (CancelF()) { ClothOrigin = Vector2d.Zero; return fail("cancelled"); }

            // the cloth starts above the inverted cloud and falls (h decreases) until it touches it
            int N = nx * ny;
            double[] h = new double[N], hprev = new double[N];
            bool[] movable = new bool[N];
            double maxCollide = double.MinValue;
            foreach (double c in collide) maxCollide = Math.Max(maxCollide, c);
            double start = maxCollide + r;
            for (int k = 0; k < N; ++k) {
                h[k] = hprev[k] = start;
                movable[k] = true;
            }
            const double damping = 0.01;
            double gravityStep = 0.2 * TimeStep * TimeStep * r;       // a length per step: relative to the cell size (#1854)
            double maxSpeed = 0.5 * r;
            // plus the steps to fall from the start down to the lowest collision height (deep pits)
            double minCollide = double.MaxValue;
            foreach (double c in collide) minCollide = Math.Min(minCollide, c);
            int maxIterations = (int)Math.Min((long)Math.Max(MaxIterations, 0) + MathUtil.ToIntSaturating((start - minCollide) / maxSpeed), int.MaxValue);

            for (Iterations = 0; Iterations < maxIterations; ++Iterations) {
                if (CancelF()) { ClothOrigin = Vector2d.Zero; Iterations = 0; return fail("cancelled"); }
                // gravity (Verlet)
                double maxMove = 0;
                for (int k = 0; k < N; ++k) {
                    if (movable[k] == false) continue;
                    double hk = h[k];
                    // terminal velocity: after a long fall (eg 40 m from the inverted pit floor down to the
                    // surroundings) the cloth would otherwise go through the springs onto objects
                    double v = Math.Max((hk - hprev[k]) * (1 - damping) - gravityStep, -maxSpeed);
                    h[k] = hk + v;
                    hprev[k] = hk;
                }
                // springs between 4-neighbours
                for (int pass = 0; pass < Math.Max(1, Rigidness); ++pass) {
                    for (int j = 0; j < ny; ++j)
                        for (int i = 0; i < nx; ++i) {
                            int k = i + nx * j;
                            if (i + 1 < nx) relax(h, movable, k, k + 1);
                            if (j + 1 < ny) relax(h, movable, k, k + nx);
                        }
                }
                // collisions
                for (int k = 0; k < N; ++k) {
                    if (movable[k] == false) continue;
                    maxMove = Math.Max(maxMove, Math.Abs(h[k] - hprev[k]));
                    if (h[k] <= collide[k]) {
                        h[k] = hprev[k] = collide[k];
                        movable[k] = false;
                    }
                }
                if (maxMove < 0.005 * r && Iterations > 10)
                    break;
            }

            // steep slopes: the stiff cloth stays above concave corners of the inverted terrain (crests of
            // faces). Particles next to settled ones are settled too if the terrain height under them differs
            // from the settled neighbour's by less than SlopeStep (continuous terrain, not an object edge),
            // spreading from particle to particle
            if (slopeStep > 0) {
                Queue<int> queue = new Queue<int>();
                for (int k = 0; k < N; ++k)
                    if (movable[k] == false) queue.Enqueue(k);
                while (queue.Count > 0) {
                    int k = queue.Dequeue();
                    int i = k % nx, j = k / nx;
                    int[] nb = { (i > 0) ? k - 1 : -1, (i + 1 < nx) ? k + 1 : -1, (j > 0) ? k - nx : -1, (j + 1 < ny) ? k + nx : -1 };
                    foreach (int m in nb) {
                        if (m < 0 || movable[m] == false) continue;
                        // inverted heights: collide[m] > collide[k] is a drop in the terrain
                        double rise = collide[k] - collide[m];
                        if (rise < slopeStep && -rise < slopeStepDown) {
                            h[m] = collide[m];
                            movable[m] = false;
                            queue.Enqueue(m);
                        }
                    }
                }
            }

            // cloth in original orientation, and classification by bilinear cloth height
            ClothHeight = new double[nx, ny];
            for (int j = 0; j < ny; ++j)
                for (int i = 0; i < nx; ++i)
                    ClothHeight[i, j] = zref - h[i + nx * j];
            bool[] settled = new bool[N];
            for (int k = 0; k < N; ++k)
                settled[k] = !movable[k];
            IsGround = new bool[n];
            gParallel.ForEach(Interval1i.Range(n), (k) => {
                if (valid[k] == false) return;
                Vector3d p = Points[k];
                double fx = (p.x - ClothOrigin.x) / r, fy = (p.y - ClothOrigin.y) / r;
                int i0 = clampi(MathUtil.FloorToIntSaturating(fx), nx - 1), j0 = clampi(MathUtil.FloorToIntSaturating(fy), ny - 1);
                double tx = MathUtil.Clamp(fx - i0, 0, 1), ty = MathUtil.Clamp(fy - j0, 0, 1);
                double c = (1 - tx) * (1 - ty) * ClothHeight[i0, j0] + tx * (1 - ty) * ClothHeight[i0 + 1, j0]
                         + (1 - tx) * ty * ClothHeight[i0, j0 + 1] + tx * ty * ClothHeight[i0 + 1, j0 + 1];
                double dz = Math.Abs(p.z - c);
                // where the cloth lies on the terrain at all four nodes, the slope is the terrain's: measure
                // perpendicular to it (the vertical distance overstates it on steep faces, and bilinear
                // interpolation between nodes on a face is off by more than the threshold). Where the cloth
                // bridges objects it stays vertical.
                if (dz > classThreshold && settled[i0 + nx * j0] && settled[i0 + 1 + nx * j0] && settled[i0 + nx * (j0 + 1)] && settled[i0 + 1 + nx * (j0 + 1)]) {
                    double gx = ((1 - ty) * (ClothHeight[i0 + 1, j0] - ClothHeight[i0, j0]) + ty * (ClothHeight[i0 + 1, j0 + 1] - ClothHeight[i0, j0 + 1])) / r;
                    double gy = ((1 - tx) * (ClothHeight[i0, j0 + 1] - ClothHeight[i0, j0]) + tx * (ClothHeight[i0 + 1, j0 + 1] - ClothHeight[i0 + 1, j0])) / r;
                    dz /= Math.Sqrt(1 + gx * gx + gy * gy);
                }
                IsGround[k] = dz <= classThreshold;
            });
            return true;
        }

        // the lengths of this Compute, in the units of the points
        double classThreshold, slopeStep, slopeStepDown;

        // the neighbour whose distance gives the spacing: the 6th, as PointCloudNormals
        const int SpacingNeighbour = 6;

        // the median distance to the 6th nearest different point over the valid points, divided by sqrt(6 / pi) (the radius of 6
        // points of area spacing^2 each), as PointCloudNormals.Spacing: in a frame centred on the points and scaled by a power of two
        // to an extent in [1, 2), so it scales bit for bit with the cloud at power-of-two scales and does not depend on a translation
        // (UTM) beyond rounding. NaN for fewer than 7 different points
        double point_spacing(bool[] valid)
        {
            var list = new List<Vector3d>();
            for (int k = 0; k < valid.Length; ++k) if (valid[k]) list.Add(Points[k]);
            list.Sort((a, b) => { int c = a.x.CompareTo(b.x); if (c == 0) c = a.y.CompareTo(b.y); return c != 0 ? c : a.z.CompareTo(b.z); });
            var unique = new List<Vector3d>(list.Count);
            foreach (Vector3d p in list)
                if (unique.Count == 0 || unique[unique.Count - 1] != p) unique.Add(p);
            int m = unique.Count, k6 = SpacingNeighbour + 1;      // (the nearest is the point itself)
            if (m < k6) return double.NaN;
            AxisAlignedBox3d box = AxisAlignedBox3d.Empty;
            foreach (Vector3d p in unique) box.Contain(p);
            double ex = box.Max.x - box.Min.x, ey = box.Max.y - box.Min.y, ez = box.Max.z - box.Min.z;
            double extent = Math.Max(ex, Math.Max(ey, ez));
            if (!(extent >= 2.3e-308) || double.IsInfinity(extent)) return double.NaN;
            int e = (int)((BitConverter.DoubleToInt64Bits(extent) >> 52) & 0x7FF) - 1023;
            double toUnit = ExactPoint3.ScaleB(1.0, -e), fromUnit = ExactPoint3.ScaleB(1.0, e);
            Vector3d center = new Vector3d(box.Min.x + 0.5 * ex, box.Min.y + 0.5 * ey, box.Min.z + 0.5 * ez);
            var pts = new Vector3d[m];
            for (int i = 0; i < m; ++i) pts[i] = (unique[i] - center) * toUnit;
            var tree = new PointCloudNormals.PointTree(pts);
            double[] d6 = new double[m];
            int[] index = new int[k6];
            double[] dist2 = new double[k6];
            for (int i = 0; i < m; ++i) {
                tree.Nearest(i, k6, index, dist2);
                d6[i] = Math.Sqrt(dist2[SpacingNeighbour]);
            }
            Array.Sort(d6);
            double median = (m % 2 == 1) ? d6[m / 2] : 0.5 * (d6[m / 2 - 1] + d6[m / 2]);
            return median / Math.Sqrt(SpacingNeighbour / Math.PI) * fromUnit;
        }

        // options that give a meaningless classification instead of a refusal: a NaN or zero time step stops the cloth (it never
        // falls), an infinite resolution makes the cloth origin infinite, a NaN threshold or slope step compares false everywhere
        // (null when they are valid, else the reason naming the option)
        string InvalidOption()
        {
            bool finitePositive(double x) => x > 0 && !double.IsInfinity(x);
            if (!finitePositive(ClothResolution)) return "ClothResolution must be finite and positive (is " + ClothResolution + ")";
            if (!finitePositive(Math.Abs(TimeStep))) return "TimeStep must be finite and not zero (is " + TimeStep + ")";
            if (!(ClassThreshold >= 0 && !double.IsInfinity(ClassThreshold))) return "ClassThreshold must be finite and non-negative (is " + ClassThreshold + ")";
            if (double.IsNaN(SlopeStep)) return "SlopeStep is NaN";
            if (double.IsNaN(SlopeStepDown)) return "SlopeStepDown is NaN";
            return null;
        }

        bool fail(string reason)
        {
            Error = reason;
            return false;
        }

        // spring between particles a and b: both movable -> each moves half way, one fixed -> the other moves
        void relax(double[] h, bool[] movable, int a, int b)
        {
            double d = h[b] - h[a];
            if (movable[a] && movable[b]) {
                h[a] += SpringFactor * d;
                h[b] -= SpringFactor * d;
            } else if (movable[a]) {
                h[a] += 2 * SpringFactor * d;
            } else if (movable[b]) {
                h[b] -= 2 * SpringFactor * d;
            }
        }

        static int clampi(int v, int n) { return Math.Max(0, Math.Min(n - 1, v)); }

        // cells without points take the collision height of the nearest filled cell (breadth first)
        static void fill_empty(double[] c, int nx, int ny)
        {
            Queue<int> queue = new Queue<int>();
            for (int k = 0; k < c.Length; ++k)
                if (!double.IsNaN(c[k])) queue.Enqueue(k);
            while (queue.Count > 0) {
                int k = queue.Dequeue();
                int i = k % nx, j = k / nx;
                int[] nb = { (i > 0) ? k - 1 : -1, (i + 1 < nx) ? k + 1 : -1, (j > 0) ? k - nx : -1, (j + 1 < ny) ? k + nx : -1 };
                foreach (int m in nb) {
                    if (m >= 0 && double.IsNaN(c[m])) {
                        c[m] = c[k];
                        queue.Enqueue(m);
                    }
                }
            }
        }
    }
}
