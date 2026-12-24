import unittest
from types import SimpleNamespace
from unittest.mock import Mock, call

from vetra_director import Timeline, bridge, orbit, pulse, ramp, retime


class DirectorTests(unittest.TestCase):
    def test_shot_boundaries_and_single_frame(self):
        t = Timeline(6, 30, [2, 3])
        self.assertEqual(t.shot(1), (0, 1, 2, 1))
        self.assertEqual(t.shot(2), (1, 0, 1, 0))
        self.assertEqual(t.shot(3), (2, 0, 3, 0))
        self.assertEqual(t.shot(5), (2, 2, 3, 1))
        for f in [-1, 6, 1.5]:
            with self.assertRaises(ValueError):
                t.shot(f)

    def test_no_cumulative_audio_drift(self):
        t = Timeline(30001, 30000/1001, [1], {"beat": 29999})
        self.assertEqual(t.sample("beat", offset=1), 48000*1001)
        self.assertEqual(t.sample(1, 44100), 1471)
        with self.assertRaises(ValueError):
            t.sample("beat", offset=2)

    def test_markers_match_cuts(self):
        t = Timeline(20, 30, [8], {"light": 8})
        scene = SimpleNamespace(timeline_markers=Mock())
        t.markers(scene)
        self.assertEqual(scene.timeline_markers.new.call_args_list, [
            call("Shot 01", frame=1), call("Shot 02", frame=9), call("light", frame=9)])
        t.cuts.clear()
        self.assertEqual(t.cuts, [8])

    def test_invalid_input(self):
        for cuts in [[0], [3, 3], [4, 2], [10], [-1], [1.2]]:
            with self.assertRaises(ValueError):
                Timeline(10, 30, cuts)
        with self.assertRaises(ValueError):
            Timeline(1, 30, events={"tail": 1})
        with self.assertRaises(ValueError):
            retime(0, [(1, 0), (1, 1)])

    def test_retime_freeze_and_reverse(self):
        knots = [(0, 10), (2, 20), (4, 20), (6, 0)]
        self.assertEqual([retime(i, knots) for i in range(-1, 8)],
                         [10, 10, 15, 20, 20, 20, 10, 0, 0])

    def test_ramps(self):
        for mode in ("in", "out", "smooth", "smoother", "linear", "slam"):
            values = [ramp(f, 0, 30, mode) for f in range(-1, 32)]
            self.assertEqual(values, sorted(values))
            self.assertEqual((values[0], values[-1]), (0, 1))

    def test_spatial_endpoints(self):
        a, b = (0, 0, 0), (2, 4, 6)
        self.assertEqual(orbit(b, 4, 0), (2, 0, 6))
        self.assertEqual(bridge(a, b, .5, (1, 0, 3)), (2, 2, 6))
        self.assertEqual(bridge(a, b, 2), b)
        self.assertEqual(bridge(a, b, -1), a)

    def test_pulse_on_cue(self):
        self.assertEqual([pulse(i, 1, 0, 0) for i in range(3)], [0, 1, 0])
        self.assertEqual([pulse(i, 2, 2, 2) for i in range(5)], [0, .5, 1, .5, 0])
