"""Convert the pinned local TinyArrow weights; never include weights in Git."""
import hashlib
import sys
from pathlib import Path

import numpy as np
import onnx
from onnx import TensorProto, helper as h, numpy_helper


source, target = map(Path, sys.argv[1:3])
if hashlib.sha256(source.read_bytes()).hexdigest() != '9841413a3fc1f7680d89f9c8e03167208ff7718596095864c7828b258968503e':
    raise ValueError('Unknown arrow weights')
with np.load(source, allow_pickle=False) as params:
    weights = [numpy_helper.from_array(params['p_' + k], k)
               for i in range(1, 5) for k in (f'w{i}', f'b{i}')]

nodes = [h.make_node('ReduceMean', ['rgb'], ['mean'], axes=[2, 3], keepdims=1),
         h.make_node('Sub', ['rgb', 'mean'], ['x0'])]
for i in range(1, 5):
    if i == 3:
        nodes.append(h.make_node('Flatten', ['x2'], ['flat']))
    inputs = ['flat' if i == 3 else f'x{i-1}', f'w{i}', f'b{i}']
    op, options = ('Conv', {'strides': [2, 2]}) if i < 3 else ('Gemm', {'transB': 1})
    nodes.append(h.make_node(op, inputs, [f'z{i}'], **options))
    if i < 4:
        nodes.append(h.make_node('LeakyRelu', [f'z{i}'], [f'x{i}'], alpha=0.1))

graph = h.make_graph(nodes, 'arrow',
                     [h.make_tensor_value_info('rgb', TensorProto.FLOAT, [1, 3, 32, 32])],
                     [h.make_tensor_value_info('z4', TensorProto.FLOAT, [1, 2])], weights)
model = h.make_model(graph, opset_imports=[h.make_opsetid('', 13)], ir_version=8)
onnx.checker.check_model(model)
onnx.save(model, target)
print(hashlib.sha256(target.read_bytes()).hexdigest())

# Optional reference run on real top-left HUD crops from a 1920x1080 client.
if sys.argv[3:]:
    import cv2
    sys.path.insert(0, str(source.resolve().parents[1]))
    from src.perception.arrow_cnn import TinyArrowRegressor

    original = TinyArrowRegressor.load(source)
    for path in sys.argv[3:]:
        hud = cv2.imdecode(np.fromfile(path, dtype=np.uint8), cv2.IMREAD_COLOR)
        patch = cv2.resize(hud[107:140, 128:161], (32, 32), interpolation=cv2.INTER_AREA)
        rgb = patch[:, :, ::-1].astype(np.float32) * (1.0 / 255.0)
        sin, cos = original.forward(rgb.transpose(2, 0, 1)[None])[0]
        print(Path(path).name, float(sin), float(cos))
