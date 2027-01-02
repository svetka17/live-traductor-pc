"""Offline instrumentation test. Tiny local graphs select a fixed ID, never translate.
Run from repo root with onnx 1.19.1 and sentencepiece 0.2.1. No downloaded models.
"""
import io
import json
from pathlib import Path
import subprocess
import tempfile

import onnx
from onnx import helper as h, TensorProto as T
import sentencepiece as sp


def graph(folder, name, nodes, inputs, out, shape, initializers=()):
    data = h.make_graph(nodes, name, inputs, [h.make_tensor_value_info(out, T.FLOAT, shape)], list(initializers))
    model = h.make_model(data, ir_version=9, opset_imports=[h.make_opsetid("", 17)])
    onnx.checker.check_model(model)
    onnx.save(model, folder / (name + "_model_quantized.onnx"))


def create(folder, size, steps, tokenizer):
    folder.mkdir()
    (folder / "source.spm").write_bytes(tokenizer)
    # Every input piece maps to <unk> except the appended EOS.
    words = {"</s>": 0, "<unk>": 1, "▁TEST": 2, "<pad>": size-1}
    words.update({f"unused_{i}": i for i in range(3, size-1)})
    (folder / "vocab.json").write_text(json.dumps(words), encoding="utf8")
    def ids(name):
        return h.make_tensor_value_info(name, T.INT64, [1, None])
    def info(name, dims):
        return h.make_tensor_value_info(name, T.FLOAT, dims)
    def integer(name, *vals):
        return h.make_tensor(name, T.INT64, [len(vals)], vals)
    node = h.make_node
    def length(inp, out, i):
        return node("Shape", [inp], [out], start=i, end=i+1)
    hidden = info("encoder_hidden_states", [1, None, 512])
    graph(folder, "encoder", [length("input_ids", "src", 1),
          node("Concat", ["one", "src", "width"], ["dims"], axis=0),
          node("ConstantOfShape", ["dims"], ["last_hidden_state"])],
          [ids("input_ids"), ids("attention_mask")], "last_hidden_state", [1, None, 512],
          [integer("one", 1), integer("width", 512)])
    def logits(name, idx):
        x = [0.] * size
        x[idx] = 1.
        x[-1] = 2.  # pad must remain excluded
        return h.make_tensor(name, T.FLOAT, [1, 1, size], x)
    for cached in [False, True]:
        args = [ids("input_ids"), ids("encoder_attention_mask")]
        nodes = [length("input_ids", "n", 1), length("encoder_attention_mask", "src", 1)]
        outputs = [info("logits", [1, 1, size])]
        init = [integer("steps", steps), logits("word", 2), logits("end", 0),
                integer("heads", 1, 8), integer("depth", 64)]
        if cached:
            nodes.extend([length("past_key_values.0.decoder.key", "past", 2),
                          node("Add", ["past","n"], ["length"]),
                          node("Equal", ["input_ids","expected"], ["token_ok"])])
            init.append(integer("expected", 2))
            ok = "token_ok"
        else:
            args.append(hidden)
            nodes.append(node("Identity", ["n"], ["length"]))
        # Different sentinels for all 24 slots. Wrong order/value forces a premature EOS.
        for side, dim in (("decoder","length"), ("encoder","src")):
            if not cached or side == "decoder":
                nodes.append(node("Concat", ["heads",dim,"depth"], [side], axis=0))
            for i in range(6):
                for j,kind in enumerate(["key","value"]):
                    name = f"{i}.{side}.{kind}"
                    slot = f"past_key_values.{name}"
                    out = "present." + name
                    init.append(h.make_tensor(name, T.FLOAT, [1], [i*2+j+1+(12 if side=="encoder" else 0)]))
                    if cached:
                        args.append(info(slot, [1,8,None,64]))
                        nodes.extend([node("ReduceMin", [slot], ["min"+name], keepdims=0),
                                      node("Equal", ["min"+name,name], ["eq"+name]),
                                      node("And", [ok,"eq"+name], ["ok"+name])])
                        ok = "ok"+name
                        if side == "encoder":
                            continue
                    nodes.append(node("Expand", [name, side], [out]))
                    outputs.append(info(out, [1,8,None,64]))
        nodes.append(node("Greater", ["length","steps"], ["done"]))
        if cached:
            nodes.extend([node("Not", [ok], ["invalid"]),node("Or", ["done","invalid"], ["stop"])])
        nodes.append(node("Where", ["stop" if cached else "done","end","word"], ["logits"]))
        name = "decoder_with_past" if cached else "decoder"
        if cached and folder.name == "bad":
            args[-1].type.tensor_type.shape.dim[1].dim_value = 4
        data = h.make_graph(nodes, name, args, outputs, init)
        model = h.make_model(data, ir_version=9, opset_imports=[h.make_opsetid("", 17)])
        onnx.checker.check_model(model)
        onnx.save(model, folder / (name + "_model_quantized.onnx"))


with tempfile.TemporaryDirectory() as name:
    folder = Path(name)
    data = io.BytesIO()
    sp.SentencePieceTrainer.train(sentence_iterator=iter(["test uno", "test dos", "test abc"]),
        model_writer=data, vocab_size=24, hard_vocab_limit=False, minloglevel=2)
    for lang, size, steps in [("en",62518,2), ("es",63430,1), ("empty",62518,0), ("limit",62518,129), ("bad",62518,2)]:
        create(folder / lang, size, steps, data.getvalue())
    subprocess.run(["dotnet","run","--project","qa/Conversation","-c","Release","--no-build",
                    "--mt-probe",str(folder)],check=True)
