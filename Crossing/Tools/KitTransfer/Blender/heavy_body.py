"""Measured LOD0 body points for camera registration. Author metres, Z up.
Use the corresponding cross-shaft ends for cap marks. Registration is an
independent check on the game rig. Recheck these points after a master edit.
"""
from math import atan2, cos, sin


def body_landmarks(asset):
    far_shore = {'CU-N14':False, 'FS-N12':True}[asset]
    if far_shore:
        hip = (.424,.334,.570)
        knee = (.475,.589,.383)
        ankle = (.500,.714,.110)
        result = {'nose':(0,.673*1.02+.020,.704+(.607-.785)*.82+.012)}
    else:
        hip = (.385,.320,.588)
        knee = (.385,.600,.350)
        ankle = (.385,.737,.089)
        result = {'nose':(0,.663*.933,.765+(.668-.785)*.85)}
        for label,sign in [('near',1),('far',-1)]:
            result[label+'_vent'] = (sign*(.424-.071*(.195-.102))*.98,
                                     .195*.933,.765+(.733-.785)*.85)
    for end,fore in [('fore',1),('aft',-1)]:
        spread = .076 if far_shore else (.047 if fore < 0 else 0)
        yaw = atan2(spread,ankle[1]-hip[1])
        for side,sign in [('near',1),('far',-1)]:
            prefix = f'{side}_{end}_'
            for part,point,offset in [('hip',hip,0),('cap',hip,.154),('knee',knee,0),
                                      ('ankle',ankle,0),('foot',ankle,0),
                                      ('ankle_stud',ankle,.127 if far_shore else .04712)]:
                x,y,z = point
                if not far_shore:
                    x += spread*(y-hip[1])/(ankle[1]-hip[1])
                result[prefix+part] = (sign*(x+offset*cos(yaw)),
                                       fore*(y-offset*sin(yaw)),0 if part=='foot' else z)
    return result
