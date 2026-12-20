// 从 physics-clawd-pet 的 src/engine/throw.ts 移植的速度采样器。
// 用松手前一小段时间（默认 80ms）的鼠标轨迹做最小二乘拟合，避免鼠标事件
// 间隔不均导致“甩出去”的速度抖动。

using System;
using System.Collections.Generic;

namespace DeskPet
{
    public class VelocitySampler
    {
        struct Sample
        {
            public double T;   // ms
            public double X;
            public double Y;
        }

        readonly List<Sample> _samples = new List<Sample>();
        readonly double _keepMs;

        public VelocitySampler(double keepMs = 400)
        {
            _keepMs = keepMs;
        }

        public void Clear()
        {
            _samples.Clear();
        }

        public void Add(double t, double x, double y)
        {
            int n = _samples.Count;
            if (n > 0 && t < _samples[n - 1].T) _samples.Clear();   // 时间回退，重新开始
            _samples.Add(new Sample { T = t, X = x, Y = y });

            double cutoff = t - _keepMs;
            int drop = 0;
            while (drop < _samples.Count - 2 && _samples[drop].T < cutoff) drop++;
            if (drop > 0) _samples.RemoveRange(0, drop);
        }

        /// <summary>窗口 [now - windowMs, now] 内的速度（px/s）。样本不足返回 0。</summary>
        public void Velocity(double now, double windowMs, out double vx, out double vy)
        {
            vx = 0; vy = 0;

            // 只取窗口内的样本
            int first = 0;
            while (first < _samples.Count && _samples[first].T < now - windowMs) first++;
            int count = _samples.Count - first;
            if (count < 2) return;

            double span = _samples[_samples.Count - 1].T - _samples[first].T;
            if (span < 8) return;

            double mt = 0, mx = 0, my = 0;
            for (int i = first; i < _samples.Count; i++)
            {
                mt += _samples[i].T;
                mx += _samples[i].X;
                my += _samples[i].Y;
            }
            mt /= count; mx /= count; my /= count;

            double stt = 0, stx = 0, sty = 0;
            for (int i = first; i < _samples.Count; i++)
            {
                double dt = _samples[i].T - mt;
                stt += dt * dt;
                stx += dt * (_samples[i].X - mx);
                sty += dt * (_samples[i].Y - my);
            }
            if (stt == 0) return;

            vx = stx / stt * 1000.0;
            vy = sty / stt * 1000.0;
        }

        /// <summary>最后一个样本距 now 的毫秒数；没有样本返回正无穷。</summary>
        public double IdleMs(double now)
        {
            int n = _samples.Count;
            return n > 0 ? now - _samples[n - 1].T : double.PositiveInfinity;
        }
    }
}
