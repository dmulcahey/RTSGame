"""Offscreen authoring controls. No Blender import or game files are required."""
from types import SimpleNamespace
import unittest

import mesh_policy as policy


class Block(dict):
    def __init__(self, name, **attrs):
        super().__init__()
        self.name = name
        self.__dict__.update(attrs)


def mesh(name, parent=None):
    return Block(name, parent=parent, type='MESH', data=Block('Shape'), material_slots=[],
                 users_collection=[], instance_collection=None, hide_render=False)


class MeshScope(unittest.TestCase):
    def test_source_before_merge_at_every_tier(self):
        for level in range(3):
            rider = mesh('Display passenger')
            rider['ridge_static_human'] = True
            coat = mesh('Sleeve', rider)
            human = mesh(f'Freight_LOD{level}.001')
            figure = mesh('Pose')
            figure.data['ridge_static_human'] = 1
            cabin = mesh(f'LiftCabin_LOD{level}')
            equipment = [cabin, mesh('Operator chair', cabin), mesh('Passenger rail'),
                         mesh('FreightRack'), mesh('FreightCaseFS'), mesh('Harbor landmark'),
                         mesh('Human unit'), mesh('Ferry occupant')]
            self.assertEqual(policy.parts(equipment + [rider, coat, human, figure]), equipment)
            self.assertTrue(all(obj.hide_render for obj in (rider, coat, human, figure)))
            self.assertTrue(all(not obj.hide_render for obj in equipment))

    def test_figure_collection_and_mixed_instance(self):
        crowd = Block('Scale studies', all_objects=[])
        crowd['ridge_static_human'] = True
        bystander = mesh('Idle figure')
        bystander.users_collection.append(crowd)
        self.assertTrue(policy.figure(bystander))
        instance = mesh('Reference instance')
        instance.instance_collection = crowd
        self.assertTrue(policy.figure(instance))
        instance.instance_collection = Block('Room', all_objects=[mesh('Chair'), bystander])
        with self.assertRaisesRegex(ValueError, 'separate'):
            policy.parts([instance])

    def test_material_alone_cannot_hide_equipment(self):
        chair = mesh('Chair')
        chair.material_slots = [SimpleNamespace(material=Block('Steel')),
                                SimpleNamespace(material=Block('FreightEast'))]
        with self.assertRaisesRegex(ValueError, 'separate'):
            policy.parts([chair])
        self.assertFalse(chair.hide_render)
        chair['ridge_static_human'] = 'false'
        with self.assertRaisesRegex(ValueError, 'boolean'):
            policy.parts([chair])

    def test_minima_still_apply_to_equipment(self):
        counts = {'HarborWest': 1, 'Display rider': 1, 'Cabin': 2, 'Freight': 3, 'Rail': 1}
        cfg = dict(required_parts=counts, preflight=dict(rules=[dict(prefix=k) for k in counts]))
        cfg['components'] = dict(figure=dict(prefixes=['HarborWest']),
                                 controls=dict(prefixes=['Cabin','Display rider','Rail'],
                                               neighbors=['FreightRack','HarborWest']))
        required, rules, components = policy.requirements(cfg, {'Display rider'}, {'Cabin', 'FreightRack'})
        self.assertEqual(required, {'Cabin': 2, 'Freight': 3, 'Rail': 1})
        self.assertEqual(components,dict(controls=dict(prefixes=['Cabin','Rail'],neighbors=['FreightRack'])))
        self.assertEqual([r['prefix'] for r in rules], list(required))
        self.assertEqual(len(counts), 5)
        # A broader prefix shared by the passenger and the equipment is still binding.
        self.assertIn('Display rider', policy.requirements(
            cfg, {'Display rider'}, {'Display rider harness'})[0])


if __name__ == '__main__':
    unittest.main()
