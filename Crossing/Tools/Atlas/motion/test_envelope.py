import unittest
import numpy as np
from envelope import assess


class Tests(unittest.TestCase):
    def setUp(self):
        self.spec = dict(asset='fixture',levels={'0':dict(
            rest=dict(floor=[[0,0,0],[2,0,0],[0,2,0]],pad=[[0,0,0],[0,0,.4]]),
            moving=['pad'],available=[[0,0,0],[2,2,.5]],require_drift=True,max_drift=.01,
            frames=[dict(frame=i,evaluated=dict(pad=[[0,0,0],[0,0,.4]]),
                         planted=dict(toe=['pad',0]),to_support=np.eye(4)) for i in range(2)],
            relationships=[dict(id='foot',type='surface',a='pad',b='floor',faces=[[0,1,2]],min=0),
                           dict(id='pin',type='attachment',a='pad',b='floor',vertex_a=0,vertex_b=0,max=.01)])})
        self.level = self.spec['levels']['0']
        self.pose = self.level['frames'][1]

    def test_rigid_and_drift(self):
        self.assertEqual(assess(self.spec)['status'],'pass')
        self.pose.pop('evaluated')
        matrix = np.eye(4)
        matrix[0,3]=.1
        self.pose['matrices']={'pad':matrix}
        self.assertEqual(assess(self.spec)['levels']['0']['failures'],['pin','contact:toe'])

    def test_deformation(self):
        self.pose['evaluated']['pad']=[[0,0,-.07],[0,0,.62]]
        result=assess(self.spec)['levels']['0']
        self.assertAlmostEqual(result['maximum_penetration'],.07)
        self.assertAlmostEqual(result['overflow'],.12)

    def test_malformed(self):
        self.pose['evaluated']['pad'][1][0]=np.inf
        with self.assertRaises(ValueError):
            assess(self.spec)
        del self.pose['evaluated']
        with self.assertRaises(ValueError):
            assess(self.spec)

    def test_engagement_and_clearance(self):
        self.level['rest']['sleeve']=[[0,0,.25],[0,0,.41]]
        self.level['relationships'].extend([
            dict(id='seat',type='engagement',a='pad',b='sleeve',axis=[0,0,1],min=.10),
            dict(id='gap',type='clearance',a='sleeve',b='floor',axis=[0,0,1],min=.2)])
        self.assertEqual(assess(self.spec)['status'],'pass')
        self.pose['evaluated']['pad'][1][2]=.29
        self.assertEqual(assess(self.spec)['levels']['0']['failures'],['seat'])

    def test_analytical_and_missing(self):
        self.level['analytical']=[[0,0,0],[2,2,.9]]
        self.assertEqual(assess(self.spec)['affected'],['0'])
        del self.level['available']
        self.assertEqual(assess(self.spec)['status'],'unverified')


if __name__=='__main__':
    unittest.main()
