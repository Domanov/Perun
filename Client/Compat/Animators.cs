using System;
using System.Reflection;
using EFT;
using HarmonyLib;
using UnityEngine;
using static Perun.Client.Compat.Constants.Animators;

namespace Perun.Client.Compat;

internal static class Animators
{
    private static readonly FieldInfo PlayerAnimators = Mode.Reflect.Field(Mode.Feature.SmoothieControl, typeof(Player), FieldAnimators);
    private static readonly Type WrapperType = Mode.Reflect.Type(Mode.Feature.SmoothieControl, TypeUnityAnimatorWrapper);
    private static readonly FieldInfo WrapperAnimator = WrapperType != null ? Mode.Reflect.Field(Mode.Feature.SmoothieControl, WrapperType, FieldAnimator) : null;

    public static Array All(Player player) => player != null && PlayerAnimators != null ? PlayerAnimators.GetValue(player) as Array : null;

    public static Animator Unity(object wrapper) => wrapper != null && WrapperAnimator != null && WrapperType.IsInstanceOfType(wrapper) ? WrapperAnimator.GetValue(wrapper) as Animator : null;
}
