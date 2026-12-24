import unittest
import numpy as np
from motion_solver import fit_segment, solve, sample
class SolverTests(unittest.TestCase):
 def test_linear(self):
  v=np.array([[i*2.,i] for i in range(8)])
  self.assertEqual(len(fit_segment(v, .1)),2)
  self.assertLess(np.max(abs(sample(solve(v,.1),v.shape)-v)),.01)
 def test_gap_stays_unsolved(self):
  v=np.array([[i,0.] if i not in (3,4,5) else [np.nan,np.nan] for i in range(8)])
  self.assertEqual(len(solve(v,1,max_gap=1)),2)
 def test_rejects_missing_endpoints(self):
  with self.assertRaises(ValueError): fit_segment(np.array([[np.nan,1.],[1.,1.]]),1)
