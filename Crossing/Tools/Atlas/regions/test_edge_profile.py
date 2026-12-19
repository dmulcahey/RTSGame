import unittest
import numpy as np
from edge_profile import edge_profile


class EdgeProfileTest(unittest.TestCase):
    def test_fault_and_recovery(self):
        image = np.zeros((32, 46, 3), dtype=np.uint8)
        span = [[-2, 15], [45, 15]]
        self.assertEqual(edge_profile(image, span, excess=15)['bright'], 0)
        image[15, 1:6] = 48
        image[14, 11:24] = 48
        image[18, 20:24] = 48  # A bright flank rules out a narrow peak.
        image[15, 35] = 12
        result = edge_profile(image, span, excess=15)
        self.assertEqual((result['samples'], result['bright'], result['longest']), (45, 14, 9))
        self.assertEqual(edge_profile(image, span[::-1], excess=15), result)
        vertical = [[y, x] for x, y in span]
        self.assertEqual(edge_profile(image.transpose(1, 0, 2), vertical, excess=15), result)

    def test_unsupported(self):
        image = np.zeros((32, 46, 3), dtype=np.uint8)
        for span in [[[12, 11], [12, 11]], [[0, 1], [11, 1]], [[-5, 14], [-1, 14]]]:
            self.assertIsNone(edge_profile(image, span, excess=15))
        for span in [[[1, 1], [np.nan, 12]], [[0, 2, 1], [11, 2, 1]]]:
            with self.assertRaises(ValueError):
                edge_profile(image, span, excess=15)
        with self.assertRaises(ValueError):
            edge_profile(image.astype(float), [[0, 8], [12, 8]], excess=1)


if __name__ == '__main__':
    unittest.main()
